using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Customers;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Notices;
using Kavanii.BackOffice.Api.Security;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Referrals;

public sealed record ReferralRunResult(int Checked, int Moved, int Rewarded, int NeedsReview, int Lapsed, int Applied);

/// <summary>Linking a practice, or why it can't be linked.</summary>
public sealed record ReferralLinkOutcome(Referral? Referral, string? Problem, int Status = StatusCodes.Status200OK)
{
    public static ReferralLinkOutcome Refused(int status, string problem) => new(null, problem, status);
}

/// <summary>
/// The referral program's rules (D1 to D8). Codes, linking a referred practice, the checks, the job that moves each
/// referral along from billing status, and the rewards. Every money step goes through <see cref="MoneyOperations"/>.
/// </summary>
public sealed class ReferralService(
    BackOfficeDbContext db,
    IStripeGateway stripe,
    MoneyOperations money,
    NoticeService notices,
    AuditLog audit,
    TimeProvider clock,
    ILogger<ReferralService> logger)
{
    /// <summary>A practice whose trial or account started this long before the referral counts as already known (D5).</summary>
    public static readonly TimeSpan KnownBefore = TimeSpan.FromDays(14);

    public const string StoppedPaying = "The practice stopped paying.";

    private const string CodeAlphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    private static string Target(BillingAccount a) => $"{a.PracticeName} ({a.PracticeId})";

    private static string Money(long cents) => MoneyMirror.Money(cents);

    /// <summary>D4: practices on a paid plan can refer, including past due, grace and a booked cancellation.</summary>
    public static bool CanRefer(BillingAccount a) => BillingStatuses.IsPaying(a.Status);

    public static string Normalise(string? code) => (code ?? "").Trim().ToUpperInvariant();

    // ---------- Codes ----------

    /// <summary>"Harbourside Dental" makes HARBOURS-7K2: the first word (letters only, up to 8) and three random characters.</summary>
    public static string MakeCode(string practiceName)
    {
        var word = new string((practiceName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => new string(w.Where(char.IsAsciiLetter).ToArray()))
            .FirstOrDefault(w => w.Length >= 3) ?? "KAVANII").ToUpperInvariant();
        if (word.Length > 8) word = word[..8];
        var tail = new StringBuilder(3);
        for (var i = 0; i < 3; i++) tail.Append(CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)]);
        return $"{word}-{tail}";
    }

    /// <summary>The practice's code, made the first time. Saves when it makes one.</summary>
    public async Task<ReferralCode> CodeForAsync(BillingAccount account, CancellationToken ct)
    {
        var existing = await db.Set<ReferralCode>().FirstOrDefaultAsync(c => c.AccountId == account.Id, ct);
        if (existing is not null) return existing;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var code = MakeCode(account.PracticeName);
            if (await db.Set<ReferralCode>().AnyAsync(c => c.Code == code, ct)) continue;
            var row = new ReferralCode { AccountId = account.Id, Code = code, CreatedUtc = Now };
            if (!CanRefer(account)) (row.DisabledUtc, row.DisabledReason) = (Now, StoppedPaying);
            db.Set<ReferralCode>().Add(row);
            try
            {
                await db.SaveChangesAsync(ct);
                return row;
            }
            catch (DbUpdateException)
            {
                db.Entry(row).State = EntityState.Detached;
                var made = await db.Set<ReferralCode>().FirstOrDefaultAsync(c => c.AccountId == account.Id, ct);
                if (made is not null) return made;
            }
        }
        throw new InvalidOperationException("Couldn't make a referral code.");
    }

    /// <summary>The referrer behind a code, or why the code can't be used to join.</summary>
    public async Task<(BillingAccount? Referrer, ReferralCode? Code, string? Problem)> FindUsableAsync(string? code, CancellationToken ct)
    {
        var value = Normalise(code);
        if (value.Length is 0 or > 20) return (null, null, "Enter a referral code.");
        var row = await db.Set<ReferralCode>().FirstOrDefaultAsync(c => c.Code == value, ct);
        if (row is null) return (null, null, "That referral code wasn't found.");
        var referrer = await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == row.AccountId, ct);
        if (referrer is null) return (null, null, "That referral code wasn't found.");
        if (row.DisabledUtc is not null || !CanRefer(referrer)) return (null, row, "That referral code isn't active any more.");
        return (referrer, row, null);
    }

    // ---------- Linking ----------

    /// <summary>
    /// Links a referred practice to the code's referrer, works out the checks, makes the welcome discount and tells the
    /// referrer. Staff can link by hand until the referral would already qualify.
    /// </summary>
    public async Task<ReferralLinkOutcome> LinkAsync(BillingAccount referred, string? code, string source, ClaimsPrincipal? staff,
        CancellationToken ct)
    {
        var settings = await ReferralSettings.ReadAsync(db, ct);
        if (!settings.Enabled) return ReferralLinkOutcome.Refused(409, "The referral program is switched off.");
        var (referrer, codeRow, problem) = await FindUsableAsync(code, ct);
        if (referrer is null) return ReferralLinkOutcome.Refused(problem == "Enter a referral code." ? 400 : 404, problem!);
        if (referrer.Id == referred.Id) return ReferralLinkOutcome.Refused(400, "A practice can't refer itself.");
        if (await db.Set<Referral>().AnyAsync(r => r.ReferredAccountId == referred.Id, ct))
            return ReferralLinkOutcome.Refused(409, "This practice has already been referred.");
        if (await db.Set<Referral>().AnyAsync(r => r.ReferredAccountId == referrer.Id && r.ReferrerAccountId == referred.Id, ct))
            return ReferralLinkOutcome.Refused(409, "These two practices can't refer each other.");
        var firstPaid = await FirstPaidAsync(referred, ct);
        if (firstPaid is { } paid && paid.AddDays(settings.DaysToWait) <= Now)
            return ReferralLinkOutcome.Refused(409,
                $"This practice first paid on {Day(paid)}, more than {settings.DaysToWait} days ago, so it can't be linked now.");

        var now = Now;
        var referral = new Referral
        {
            ReferrerAccountId = referrer.Id,
            ReferredAccountId = referred.Id,
            Code = codeRow!.Code,
            Source = source,
            Status = BillingStatuses.IsTrial(referred.Status) ? ReferralStatuses.Trial : ReferralStatuses.SignedUp,
            CreatedByName = staff is null ? null : Cut(staff.FindFirst(StaffClaims.Name)?.Value ?? "Staff", 200),
            CreatedUtc = now,
            UpdatedUtc = now,
        };
        referral.Flags = ReferralFlags.Join(await ChecksAsync(referral, referrer, referred, ct));
        if (firstPaid is { } p)
        {
            referral.FirstPaidUtc = p;
            referral.QualifiesUtc = p.AddDays(settings.DaysToWait);
            referral.Status = ReferralStatuses.Waiting;
        }
        db.Set<Referral>().Add(referral);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.Entry(referral).State = EntityState.Detached;
            return ReferralLinkOutcome.Refused(409, "This practice has already been referred.");
        }

        // The pipeline shows where the practice came from.
        var leads = await db.Set<Lead>().Where(l => l.LinkedAccountId == referred.Id && l.Source != LeadSources.Referral).ToListAsync(ct);
        foreach (var lead in leads) (lead.Source, lead.UpdatedUtc) = (LeadSources.Referral, now);
        await db.SaveChangesAsync(ct);

        var detail = $"{referred.PracticeName} referred by {referrer.PracticeName} with code {referral.Code} ({ReferralSources.Label(source)})." +
                     (referral.Flags.Length > 0 ? " Checks raised: " + string.Join("; ", ReferralFlags.Split(referral.Flags).Select(ReferralFlags.Label)) + "." : "");
        if (staff is not null) await audit.WriteStaffAsync(staff, ReferralAuditActions.Link, Target(referred), AuditStatus.Success, detail);
        else await audit.WriteAsync(AuditActorTypes.Service, source, ReferralSources.Label(source), ReferralAuditActions.Joined,
            Target(referred), AuditStatus.Success, detail);

        // The welcome discount is for the first invoice, so only before the practice has paid.
        if (firstPaid is null && settings.ReferredRewardCents > 0)
            await GiveAsync(referral, referred, ReferralRewardSides.Referred, settings.ReferredRewardCents,
                $"Welcome discount: joined with {referrer.PracticeName}'s referral code {referral.Code}.", ct);

        await notices.QueueAsync(referrer, NoticeTriggers.ReferralJoined, referral.Id.ToString("N"),
            new NoticeValues(referrer.PracticeName, Amount: Money(settings.ReferrerRewardCents), ReferredPractice: referred.PracticeName,
                Days: settings.DaysToWait.ToString(), Link: NoticeTriggers.DefaultLink),
            ReferralSources.Label(source), referral.Id.ToString(), ct: ct);
        return new ReferralLinkOutcome(referral, null);
    }

    // ---------- Checks (D5) ----------

    /// <summary>The checks that send a referral to review: same owner email or domain, same organisation, already known.</summary>
    public async Task<List<string>> ChecksAsync(Referral referral, BillingAccount referrer, BillingAccount referred, CancellationToken ct)
    {
        var flags = new List<string>();
        var ids = new[] { referrer.Id, referred.Id };
        var contacts = await db.Set<CustomerContact>().AsNoTracking()
            .Where(c => ids.Contains(c.AccountId) && c.Email != null)
            .Select(c => new { c.AccountId, c.Email, c.Role, c.IsPrimary }).ToListAsync(ct);
        static string? Owner<T>(IEnumerable<T> rows, Func<T, string?> email, Func<T, bool> owner, Func<T, bool> primary)
        {
            var list = rows.ToList();
            return (list.FirstOrDefault(owner) is { } o ? email(o) : list.FirstOrDefault(primary) is { } p ? email(p) : null)
                ?.Trim().ToLowerInvariant();
        }
        var emailsOf = (Guid id) => contacts.Where(c => c.AccountId == id).ToList();
        var referrerEmail = Owner(emailsOf(referrer.Id), c => c.Email, c => c.Role == ContactRoles.Owner, c => c.IsPrimary);
        var referredEmail = Owner(emailsOf(referred.Id), c => c.Email, c => c.Role == ContactRoles.Owner, c => c.IsPrimary);
        if (referrerEmail is not null && referrerEmail == referredEmail) flags.Add(ReferralFlags.SameEmail);
        else
        {
            var referrerDomains = emailsOf(referrer.Id).Select(c => MarketingRules.Domain(c.Email)).OfType<string>().ToHashSet();
            if (emailsOf(referred.Id).Select(c => MarketingRules.Domain(c.Email)).OfType<string>().Any(referrerDomains.Contains))
                flags.Add(ReferralFlags.SameDomain);
        }
        if (referrer.OrgNumber is not null && referrer.OrgNumber == referred.OrgNumber) flags.Add(ReferralFlags.SameOrganisation);

        var at = referral.CreatedUtc;
        var knownFrom = at - KnownBefore;
        var yearBefore = at.AddDays(-365);
        var paidBefore = await db.BillingInvoices.AnyAsync(i => i.AccountId == referred.Id && i.PaidUtc != null && i.PaidUtc < at &&
                                                                 i.AmountPaidCents > 0, ct);
        var startedBefore = (referred.TrialStartedUtc ?? referred.CreatedUtc) is var started && started < knownFrom && started > yearBefore;
        var leadBefore = await db.Set<Lead>().AnyAsync(l => l.LinkedAccountId == referred.Id && l.CreatedUtc < knownFrom &&
                                                            l.CreatedUtc > yearBefore, ct);
        if (paidBefore || startedBefore || leadBefore) flags.Add(ReferralFlags.AlreadyKnown);
        return flags;
    }

    /// <summary>Rewarded referrals for this referrer in the year to now, not counting reversed or refused ones.</summary>
    private Task<int> RewardsThisYearAsync(Guid referrerId, CancellationToken ct)
    {
        var since = Now.AddDays(-365);
        return db.Set<ReferralReward>().CountAsync(r => r.AccountId == referrerId && r.Side == ReferralRewardSides.Referrer &&
                                                        r.CreatedUtc > since && r.Status != ReferralRewardStatuses.Reversed &&
                                                        r.Status != ReferralRewardStatuses.Rejected, ct);
    }

    // ---------- The job ----------

    /// <summary>When the practice first paid a subscription invoice, or null.</summary>
    private async Task<DateTime?> FirstPaidAsync(BillingAccount a, CancellationToken ct) =>
        a.FirstPaidUtc ?? await db.BillingInvoices
            .Where(i => i.AccountId == a.Id && i.Kind == InvoiceKinds.Subscription && i.PaidUtc != null && i.AmountPaidCents > 0)
            .OrderBy(i => i.PaidUtc).Select(i => i.PaidUtc).FirstOrDefaultAsync(ct);

    /// <summary>
    /// Moves every open referral along from billing status (daily, and from Check now), puts waiting rewards onto
    /// invoices, marks used ones, and turns codes off or on as practices stop or start paying.
    /// </summary>
    public async Task<ReferralRunResult> RunAsync(CancellationToken ct)
    {
        var settings = await ReferralSettings.ReadAsync(db, ct);
        int moved = 0, rewarded = 0, review = 0, lapsed = 0;
        await RefreshCodesAsync(ct);

        var open = await db.Set<Referral>().Where(r => ReferralStatuses.Open.Contains(r.Status)).ToListAsync(ct);
        var accountIds = open.SelectMany(r => new[] { r.ReferrerAccountId, r.ReferredAccountId }).Distinct().ToList();
        var accounts = await db.BillingAccounts.Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        foreach (var r in open)
        {
            if (!accounts.TryGetValue(r.ReferrerAccountId, out var referrer) || !accounts.TryGetValue(r.ReferredAccountId, out var referred))
                continue;
            var before = r.Status;
            await StepAsync(r, referrer, referred, settings, ct);
            if (r.Status != before)
            {
                moved++;
                if (r.Status == ReferralStatuses.Rewarded) rewarded++;
                if (r.Status == ReferralStatuses.NeedsReview) review++;
                if (r.Status == ReferralStatuses.Lapsed) lapsed++;
            }
        }
        await db.SaveChangesAsync(ct);
        var applied = await RewardUpkeepAsync(settings, ct);
        return new ReferralRunResult(open.Count, moved, rewarded, review, lapsed, applied);
    }

    private async Task RefreshCodesAsync(CancellationToken ct)
    {
        var codes = await db.Set<ReferralCode>().ToListAsync(ct);
        if (codes.Count == 0) return;
        var ids = codes.Select(c => c.AccountId).ToList();
        var statuses = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.Status, ct);
        foreach (var c in codes)
        {
            var paying = BillingStatuses.IsPaying(statuses.GetValueOrDefault(c.AccountId));
            if (!paying && c.DisabledUtc is null) (c.DisabledUtc, c.DisabledReason) = (Now, StoppedPaying);
            else if (paying && c.DisabledUtc is not null && c.DisabledReason == StoppedPaying) (c.DisabledUtc, c.DisabledReason) = (null, null);
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task StepAsync(Referral r, BillingAccount referrer, BillingAccount referred, ReferralSettings settings, CancellationToken ct)
    {
        var now = Now;
        void Set(string status, string? reason = null)
        {
            if (r.Status == status && r.StatusReason == reason) return;
            (r.Status, r.StatusReason, r.UpdatedUtc) = (status, reason, now);
        }

        if (!CanRefer(referrer))
        {
            Set(ReferralStatuses.Lapsed, $"{referrer.PracticeName} stopped paying, so rewards not yet earned lapsed.");
            await LapseRewardsAsync(r, ct);
            return;
        }

        var firstPaid = await FirstPaidAsync(referred, ct);
        if (firstPaid is null)
        {
            if (BillingStatuses.EndedStatuses.Contains(referred.Status)) Set(ReferralStatuses.Lapsed, "The trial ended without a paid plan.");
            else Set(BillingStatuses.IsTrial(referred.Status) ? ReferralStatuses.Trial : ReferralStatuses.SignedUp);
            return;
        }

        if (r.FirstPaidUtc is null)
        {
            r.FirstPaidUtc = firstPaid;
            r.QualifiesUtc = firstPaid.Value.AddDays(settings.DaysToWait);
            Set(ReferralStatuses.Waiting);
        }

        var since = r.FirstPaidUtc.Value;
        var refunded = await db.Set<BillingRefund>().AnyAsync(x => x.AccountId == referred.Id && x.CreatedUtc >= since &&
                                                                    x.Status != "failed" && x.Status != "canceled", ct);
        if (refunded && r.RewardedUtc is null)
        {
            Set(ReferralStatuses.Lapsed, "Refunded within the wait, so no reward.");
            return;
        }
        if (BillingStatuses.EndedStatuses.Contains(referred.Status))
        {
            Set(ReferralStatuses.Lapsed, "Cancelled within the wait, so no reward.");
            return;
        }
        if (r.Status == ReferralStatuses.Trial || r.Status == ReferralStatuses.SignedUp) Set(ReferralStatuses.Waiting);
        if (now < r.QualifiesUtc) return;
        if (referred.CancelAtPeriodEnd || referred.Status == BillingStatuses.CancellationScheduled)
        {
            Set(r.Status, "Their plan is set to end, so the reward waits.");
            return;
        }

        var flags = await ChecksAsync(r, referrer, referred, ct);
        if (await RewardsThisYearAsync(referrer.Id, ct) >= settings.YearlyCap) flags.Add(ReferralFlags.OverCap);
        r.Flags = ReferralFlags.Join(flags);
        if (flags.Count > 0 && !r.ReviewApproved)
        {
            Set(ReferralStatuses.NeedsReview, "Qualified. A person needs to look at the checks before the reward.");
            return;
        }
        await RewardAsync(r, referrer, referred, settings, ct);
    }

    private async Task RewardAsync(Referral r, BillingAccount referrer, BillingAccount referred, ReferralSettings settings, CancellationToken ct)
    {
        var now = Now;
        (r.Status, r.StatusReason, r.RewardedUtc, r.UpdatedUtc) = (ReferralStatuses.Rewarded, null, now, now);
        await db.SaveChangesAsync(ct);
        if (settings.ReferrerRewardCents <= 0) return;
        var reward = await GiveAsync(r, referrer, ReferralRewardSides.Referrer, settings.ReferrerRewardCents,
            $"Referral reward: {referred.PracticeName} joined with code {r.Code} and has paid for {settings.DaysToWait} days.", ct);
        if (reward?.Status == ReferralRewardStatuses.Applied) await TellRewardedAsync(reward, referrer, ct);
    }

    /// <summary>Makes one side's reward and its money request (which runs straight away at or under the limit).</summary>
    private async Task<ReferralReward?> GiveAsync(Referral r, BillingAccount account, string side, long amountCents, string reason,
        CancellationToken ct)
    {
        if (await db.Set<ReferralReward>().AnyAsync(x => x.ReferralId == r.Id && x.Side == side, ct)) return null;
        var reward = new ReferralReward
        {
            ReferralId = r.Id, AccountId = account.Id, Side = side, AmountCents = amountCents,
            CreatedUtc = Now, UpdatedUtc = Now,
        };
        db.Set<ReferralReward>().Add(reward);
        await db.SaveChangesAsync(ct);
        try
        {
            await money.CreateReferralRewardAsync(account, reward, reason, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // The request is recorded as failed (or wasn't made); the money page shows it and it can be tried again.
            logger.LogWarning(e, "Couldn't make the {Side} reward for referral {ReferralId}.", side, r.Id);
        }
        return reward;
    }

    private async Task LapseRewardsAsync(Referral r, CancellationToken ct)
    {
        // Only the referrer's reward not yet given lapses; a welcome discount already made stays the practice's.
        var waiting = await db.Set<ReferralReward>().Where(x => x.ReferralId == r.Id && x.Side == ReferralRewardSides.Referrer &&
                                                               x.Status == ReferralRewardStatuses.Pending).ToListAsync(ct);
        foreach (var w in waiting) (w.Status, w.UpdatedUtc) = (ReferralRewardStatuses.Rejected, Now);
    }

    /// <summary>Waiting rewards onto invoices, used ones marked, and the referrer told once theirs is on. Returns how many went on.</summary>
    private async Task<int> RewardUpkeepAsync(ReferralSettings settings, CancellationToken ct)
    {
        var rewards = await db.Set<ReferralReward>().Where(x => ReferralRewardStatuses.Waiting.Contains(x.Status)).ToListAsync(ct);
        if (rewards.Count == 0) return 0;
        var ids = rewards.Select(x => x.AccountId).Distinct().ToList();
        var accounts = await db.BillingAccounts.Where(a => ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        var requestIds = rewards.Where(x => x.MoneyRequestId != null).Select(x => x.MoneyRequestId!.Value).ToList();
        var requests = await db.MoneyRequests.AsNoTracking().Where(m => requestIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.Status, ct);
        var applied = 0;
        foreach (var reward in rewards)
        {
            if (!accounts.TryGetValue(reward.AccountId, out var account)) continue;
            if (reward.Status == ReferralRewardStatuses.Pending && reward.MoneyRequestId is { } mr &&
                requests.GetValueOrDefault(mr) is MoneyRequestStatuses.Rejected or MoneyRequestStatuses.Cancelled)
            {
                (reward.Status, reward.UpdatedUtc) = (ReferralRewardStatuses.Rejected, Now);
                continue;
            }
            if (reward.Status == ReferralRewardStatuses.Ready && await ReferralRewards.TryApplyAsync(db, stripe, reward, account, Now, ct))
                applied++;
            if (reward.Status != ReferralRewardStatuses.Applied || reward.AppliedUtc is not { } on) continue;
            if (reward.Side == ReferralRewardSides.Referred)
            {
                if (account.FirstPaidUtc is { } paid) (reward.Status, reward.UsedUtc, reward.UpdatedUtc) = (ReferralRewardStatuses.Used, paid, Now);
            }
            else
            {
                var used = await db.BillingInvoices.Where(i => i.AccountId == account.Id && i.Kind == InvoiceKinds.Subscription &&
                                                               i.InvoiceDate > on && (i.Status == "paid" || i.Status == "open"))
                    .OrderBy(i => i.InvoiceDate).Select(i => (DateTime?)i.InvoiceDate).FirstOrDefaultAsync(ct);
                if (used is not null) (reward.Status, reward.UsedUtc, reward.UpdatedUtc) = (ReferralRewardStatuses.Used, used, Now);
                await TellRewardedAsync(reward, account, ct);
            }
        }
        await db.SaveChangesAsync(ct);
        return applied;
    }

    /// <summary>The "you've earned it" notice (once per reward: the notice id carries the reward).</summary>
    private async Task TellRewardedAsync(ReferralReward reward, BillingAccount referrer, CancellationToken ct)
    {
        var referredId = await db.Set<Referral>().Where(r => r.Id == reward.ReferralId).Select(r => r.ReferredAccountId).FirstAsync(ct);
        var name = await db.BillingAccounts.Where(a => a.Id == referredId).Select(a => a.PracticeName).FirstAsync(ct);
        await notices.QueueAsync(referrer, NoticeTriggers.ReferralRewarded, reward.Id.ToString("N"),
            new NoticeValues(referrer.PracticeName, Amount: Money(reward.AmountCents), ReferredPractice: name, Link: NoticeTriggers.DefaultLink),
            MoneyOperations.ReferralProgramName, reward.Id.ToString(), ct: ct);
    }

    // ---------- Staff decisions ----------

    /// <summary>Lets a referral that needs review go ahead: the reward is given now if it has qualified.</summary>
    public async Task<string?> ApproveAsync(Referral r, string? note, ClaimsPrincipal staff, CancellationToken ct)
    {
        if (r.Status != ReferralStatuses.NeedsReview && !(ReferralStatuses.IsOpen(r.Status) && r.Flags.Length > 0))
            return "Only a referral with checks raised, or waiting for review, can be approved.";
        var accounts = await db.BillingAccounts.Where(a => a.Id == r.ReferrerAccountId || a.Id == r.ReferredAccountId)
            .ToDictionaryAsync(a => a.Id, ct);
        var referrer = accounts[r.ReferrerAccountId];
        var referred = accounts[r.ReferredAccountId];
        var now = Now;
        (r.ReviewApproved, r.ReviewedById, r.ReviewedByName, r.ReviewedUtc, r.ReviewNote, r.UpdatedUtc) =
            (true, Cut(MoneyOperations.StaffId(staff), 64), Cut(staff.FindFirst(StaffClaims.Name)?.Value ?? "Staff", 200), now,
             Cut(note?.Trim(), 500), now);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(staff, ReferralAuditActions.Approve, Target(referred), AuditStatus.Success,
            $"Let the referral from {referrer.PracticeName} go ahead despite: " +
            string.Join("; ", ReferralFlags.Split(r.Flags).Select(ReferralFlags.Label)) + (string.IsNullOrWhiteSpace(note) ? "." : $". Note: {note.Trim()}"));
        if (r.Status == ReferralStatuses.NeedsReview)
        {
            var settings = await ReferralSettings.ReadAsync(db, ct);
            r.Status = ReferralStatuses.Waiting;
            await StepAsync(r, referrer, referred, settings, ct);
            await db.SaveChangesAsync(ct);
        }
        return null;
    }

    public async Task<string?> RejectAsync(Referral r, string reason, ClaimsPrincipal staff, CancellationToken ct)
    {
        if (!ReferralStatuses.IsOpen(r.Status)) return $"This referral is already {ReferralStatuses.Label(r.Status).ToLowerInvariant()}.";
        var now = Now;
        (r.Status, r.StatusReason, r.ReviewApproved, r.ReviewedById, r.ReviewedByName, r.ReviewedUtc, r.ReviewNote, r.UpdatedUtc) =
            (ReferralStatuses.Rejected, Cut("Rejected: " + reason, 500), false, Cut(MoneyOperations.StaffId(staff), 64),
             Cut(staff.FindFirst(StaffClaims.Name)?.Value ?? "Staff", 200), now, Cut(reason, 500), now);
        await LapseRewardsAsync(r, ct);
        await db.SaveChangesAsync(ct);
        var referred = await db.BillingAccounts.AsNoTracking().FirstAsync(a => a.Id == r.ReferredAccountId, ct);
        await audit.WriteStaffAsync(staff, ReferralAuditActions.Reject, Target(referred), AuditStatus.Success,
            $"Rejected the referral (code {r.Code}). Why: {reason}");
        return null;
    }

    /// <summary>
    /// Takes a reward back: one still waiting for approval or an invoice is stopped; one on the subscription is taken off
    /// before the invoice uses it. A used reward can't be reversed here.
    /// </summary>
    public async Task<string?> ReverseAsync(ReferralReward reward, string reason, ClaimsPrincipal staff, CancellationToken ct)
    {
        if (!ReferralRewardStatuses.Waiting.Contains(reward.Status))
            return reward.Status == ReferralRewardStatuses.Used
                ? "This discount has already come off an invoice. Use a one-off charge on the billing page if it must be taken back."
                : $"This reward is already {ReferralRewardStatuses.Label(reward.Status).ToLowerInvariant()}.";
        var account = await db.BillingAccounts.FirstAsync(a => a.Id == reward.AccountId, ct);
        if (reward.Status == ReferralRewardStatuses.Applied && account.StripeSubscriptionId is not null &&
            !(reward.Side == ReferralRewardSides.Referred && account.FirstPaidUtc is null && account.Status == BillingStatuses.Cancelled))
        {
            if (!stripe.IsConfigured) return BillingMessages.NotConnected;
            try
            {
                await stripe.RemoveSubscriptionDiscountAsync(account.StripeSubscriptionId, ct);
            }
            catch (StripeGatewayException e)
            {
                return "Stripe didn't take the discount off: " + e.Message;
            }
        }
        var wasPending = reward.Status == ReferralRewardStatuses.Pending;
        (reward.Status, reward.ReversedUtc, reward.ReversedReason, reward.UpdatedUtc) =
            (ReferralRewardStatuses.Reversed, Now, Cut(reason, 500), Now);
        if (wasPending && reward.MoneyRequestId is { } id)
            await db.MoneyRequests.Where(m => m.Id == id && m.Status == MoneyRequestStatuses.PendingApproval)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MoneyRequestStatuses.Cancelled)
                    .SetProperty(m => m.Outcome, "Cancelled: the referral reward was reversed.")
                    .SetProperty(m => m.UpdatedUtc, Now), ct);
        await db.SaveChangesAsync(ct);
        await audit.WriteStaffAsync(staff, ReferralAuditActions.Reverse, Target(account), AuditStatus.Success,
            $"Reversed the {ReferralRewardSides.Label(reward.Side).ToLowerInvariant()} of {Money(reward.AmountCents)}. Why: {reason}");
        return null;
    }

    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

    /// <summary>"13 December 2026". The server runs with invariant globalization, so en-AU can't be loaded there.</summary>
    private static string Day(DateTime value) => value.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
}
