using System.Security.Claims;
using Kavanii.BackOffice.Api.Audit;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Customers;

public static class CustomerAuditActions
{
    public const string ContactAdd = "customer.contact.add";
    public const string ContactUpdate = "customer.contact.update";
    public const string ContactArchive = "customer.contact.archive";
    public const string NoteAdd = "customer.note.add";
    public const string Profile = "customer.profile";
}

/// <summary>
/// The native CRM: customer organisations (billing accounts) with their business contacts, notes and profile, and the
/// Customer 360 view that pulls billing, trial and support together. Every role but Technical can look and update.
/// Business contacts only: the Back Office never holds patient data.
/// </summary>
public static class CustomerEndpoints
{
    public const int MaxNote = 4000;
    public const int MaxContactNotes = 1000;
    public const int PageSize = 50;
    public const int TimelineLimit = 100;
    public const int MinLookupDigits = 6;

    /// <summary>Suggestions for the profile form; staff may type others.</summary>
    public static readonly string[] SuggestedSpecialties =
    [
        "Allied health", "Chiropractic", "Dietetics", "Exercise physiology", "General practice", "Massage therapy",
        "Occupational therapy", "Osteopathy", "Physiotherapy", "Podiatry", "Psychology", "Speech pathology",
    ];

    public static void MapCustomerEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/customers").WithTags("Customers").RequireAuthorization(Policies.CustomersView);
        var edit = app.MapGroup("/api/customers").WithTags("Customers").RequireAuthorization(Perms.Policy(Perms.CustomersEdit));
        g.MapGet("", List);
        g.MapGet("/options", Options);
        g.MapGet("/lookup", Lookup);
        g.MapGet("/{id:guid}", Detail);
        edit.MapPost("/{id:guid}/profile", Profile);
        g.MapGet("/{id:guid}/contacts", Contacts);
        edit.MapPost("/{id:guid}/contacts", AddContact);
        edit.MapPut("/{id:guid}/contacts/{contactId:guid}", UpdateContact);
        edit.MapPost("/{id:guid}/contacts/{contactId:guid}/archive", ArchiveContact);
        g.MapGet("/{id:guid}/notes", Notes);
        edit.MapPost("/{id:guid}/notes", AddNote);
    }

    private static IResult Problem(int status, string message) => Results.Problem(title: message, statusCode: status);

    private static IResult Bad(string message) => Problem(StatusCodes.Status400BadRequest, message);

    private static IResult NotFound() => Problem(StatusCodes.Status404NotFound, "That customer wasn't found.");

    private static IResult ContactNotFound() => Problem(StatusCodes.Status404NotFound, "That contact wasn't found.");

    internal static string Target(BillingAccount a) => $"{OrgNumbers.Format(a.OrgNumber)} ({a.Id})";

    private static IQueryable<SupportTicket> OpenTickets(BackOfficeDbContext db) =>
        db.SupportTickets.Where(t => TicketStatuses.Active.Contains(t.Status));

    /// <summary>Loads the account (tracked) after making sure it has its org number.</summary>
    private static async Task<BillingAccount?> AccountAsync(BackOfficeDbContext db, Guid id, CancellationToken ct)
    {
        if (await OrgNumberAssigner.EnsureAsync(db, id, ct) is null) return null;
        return await db.BillingAccounts.FirstOrDefaultAsync(a => a.Id == id, ct);
    }

    // ---------- List ----------

    /// <summary>The order statuses are grouped in: paying, then trials, then overdue, then ended (as on the status tiles).</summary>
    public static readonly string[] StatusGroupOrder =
    [
        BillingStatuses.Active, BillingStatuses.Reactivated, BillingStatuses.CancellationScheduled,
        BillingStatuses.PendingActivation, BillingStatuses.Trial, BillingStatuses.TrialExtended,
        BillingStatuses.PastDue, BillingStatuses.GracePeriod, BillingStatuses.Suspended,
        BillingStatuses.TrialExpired, BillingStatuses.Cancelled,
    ];

    /// <summary>A status's place in <see cref="StatusGroupOrder"/>, as SQL (any other status last).</summary>
    private static readonly System.Linq.Expressions.Expression<Func<BillingAccount, int>> StatusRank = BuildStatusRank();

    private static System.Linq.Expressions.Expression<Func<BillingAccount, int>> BuildStatusRank()
    {
        var a = System.Linq.Expressions.Expression.Parameter(typeof(BillingAccount), "a");
        var status = System.Linq.Expressions.Expression.Property(a, nameof(BillingAccount.Status));
        System.Linq.Expressions.Expression body = System.Linq.Expressions.Expression.Constant(StatusGroupOrder.Length);
        for (var i = StatusGroupOrder.Length - 1; i >= 0; i--)
            body = System.Linq.Expressions.Expression.Condition(
                System.Linq.Expressions.Expression.Equal(status, System.Linq.Expressions.Expression.Constant(StatusGroupOrder[i])),
                System.Linq.Expressions.Expression.Constant(i), body);
        return System.Linq.Expressions.Expression.Lambda<Func<BillingAccount, int>>(body, a);
    }

    private static async Task<IResult> List(BackOfficeDbContext db, ClaimsPrincipal user, string? search, string? status,
        string? specialty, string? manager, int? page, int? pageSize, string? sort, string? group, CancellationToken ct)
    {
        await OrgNumberAssigner.EnsureAllAsync(db, ct);

        var query = db.BillingAccounts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(specialty))
        {
            var sp = specialty.Trim().ToLower();
            query = query.Where(a => a.Specialty != null && a.Specialty.ToLower() == sp);
        }

        if (!string.IsNullOrWhiteSpace(manager))
        {
            var m = manager.Trim().ToLowerInvariant();
            if (m == "none") query = query.Where(a => a.AccountManagerId == null);
            else
            {
                Guid managerId;
                if (m == "me") managerId = Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var me) ? me : Guid.Empty;
                else if (!Guid.TryParse(m, out managerId)) return Bad("Choose an account manager from the list.");
                query = query.Where(a => a.AccountManagerId == managerId);
            }
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            var lower = text.ToLowerInvariant();
            var org = OrgNumbers.Parse(text);
            var digits = PhoneNumbers.Normalise(text);
            var phone = digits is { Length: >= MinLookupDigits } ? digits : null;
            var contacts = db.Set<CustomerContact>().Where(c => !c.IsArchived);
            query = query.Where(a =>
                a.PracticeName.ToLower().Contains(lower) ||
                (org != null && a.OrgNumber == org) ||
                contacts.Any(c => c.AccountId == a.Id &&
                    ((c.Email != null && c.Email.Contains(lower)) ||
                     (phone != null && c.PhoneDigits != null && c.PhoneDigits.Contains(phone)))));
        }

        // How many of each status match the other filters (the status chips show these).
        var statusCounts = (await query.GroupBy(a => a.Status).Select(x => new { x.Key, Count = x.Count() }).ToListAsync(ct))
            .ToDictionary(x => x.Key, x => x.Count);

        if (!string.IsNullOrWhiteSpace(status))
        {
            var s = status.Trim().ToLowerInvariant();
            if (!BillingStatuses.All.Contains(s))
                return Bad("Status must be trial, active, past_due, cancelled or trial_expired.");
            query = query.Where(a => a.Status == s);
        }

        var openTickets = OpenTickets(db);
        var groupKey = (group ?? "").Trim().ToLowerInvariant();
        if (groupKey is not ("" or "status")) return Bad("Group must be status, or left out.");
        // Grouped by status: the statuses come in the order of the status tiles, each sorted as chosen.
        var byStatus = groupKey == "status";
        IOrderedQueryable<BillingAccount> Order<TKey>(System.Linq.Expressions.Expression<Func<BillingAccount, TKey>> key, bool desc) =>
            byStatus
                ? desc ? query.OrderBy(StatusRank).ThenByDescending(key) : query.OrderBy(StatusRank).ThenBy(key)
                : desc ? query.OrderByDescending(key) : query.OrderBy(key);
        IOrderedQueryable<BillingAccount>? ordered = (sort ?? "name").Trim().ToLowerInvariant() switch
        {
            "name" or "" => Order(a => a.PracticeName, false),
            "-name" => Order(a => a.PracticeName, true),
            "org" => Order(a => a.OrgNumber, false),
            "-org" => Order(a => a.OrgNumber, true),
            "newest" => Order(a => a.CreatedUtc, true),
            "oldest" => Order(a => a.CreatedUtc, false),
            "tickets" => Order(a => openTickets.Count(t => t.PracticeId == a.PracticeId), true)
                .ThenBy(a => a.PracticeName),
            _ => null,
        };
        if (ordered is null) return Bad("Sort must be name, -name, org, -org, newest, oldest or tickets.");

        var size = Math.Clamp(pageSize ?? PageSize, 1, 100);
        var number = Math.Max(1, page ?? 1);
        var total = await query.CountAsync(ct);
        var rows = await ordered.ThenBy(a => a.OrgNumber).ThenBy(a => a.Id)
            .Skip((number - 1) * size).Take(size).ToListAsync(ct);

        var practiceIds = rows.Select(a => (Guid?)a.PracticeId).ToList();
        var open = await OpenTickets(db).Where(t => practiceIds.Contains(t.PracticeId))
            .GroupBy(t => t.PracticeId).Select(x => new { x.Key, Count = x.Count() }).ToListAsync(ct);
        var openBy = open.ToDictionary(x => x.Key!.Value, x => x.Count);
        var managerIds = rows.Where(a => a.AccountManagerId != null).Select(a => a.AccountManagerId!.Value).Distinct().ToList();
        var names = await StaffNamesAsync(db, managerIds, ct);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.Name, ct);

        var items = rows.Select(a => new CustomerRowDto(a.Id, a.PracticeId, a.OrgNumber, OrgNumbers.Format(a.OrgNumber),
            a.PracticeName, a.Specialty, a.PlanCode, a.PlanCode is { } pc && plans.TryGetValue(pc, out var pn) ? pn : null,
            a.Status, a.AccountManagerId,
            a.AccountManagerId is { } mid && names.TryGetValue(mid, out var mn) ? mn : null,
            openBy.GetValueOrDefault(a.PracticeId))).ToList();
        return Results.Ok(new CustomerPageDto(items, total, number, size,
            BillingStatuses.All.ToDictionary(x => x, x => statusCounts.GetValueOrDefault(x))));
    }

    private static async Task<Dictionary<Guid, string>> StaffNamesAsync(BackOfficeDbContext db, List<Guid> ids,
        CancellationToken ct) =>
        ids.Count == 0
            ? []
            : await db.StaffUsers.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name, ct);

    // ---------- Options (account managers, specialties, contact roles) ----------

    private static async Task<IResult> Options(BackOfficeDbContext db, CancellationToken ct)
    {
        var managers = await db.StaffUsers.AsNoTracking()
            .Where(s => s.IsActive).Where(Perms.Any(Perms.CustomersView))
            .OrderBy(s => s.Name).Select(s => new StaffRefDto(s.Id, s.Name)).ToListAsync(ct);
        var used = await db.BillingAccounts.AsNoTracking().Where(a => a.Specialty != null)
            .Select(a => a.Specialty!).Distinct().ToListAsync(ct);
        var specialties = used.Concat(SuggestedSpecialties).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var roles = ContactRoles.All.Select(r => new ContactRoleDto(r, ContactRoles.Label(r))).ToList();
        return Results.Ok(new CustomerOptionsDto(managers, specialties, roles));
    }

    // ---------- Customer 360 ----------

    private static async Task<IResult> Detail(Guid id, BackOfficeDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var a = await AccountAsync(db, id, ct);
        return a is null ? NotFound() : Results.Ok(await DetailAsync(db, a, clock.GetUtcNow().UtcDateTime, ct));
    }

    internal static async Task<CustomerDetailDto> DetailAsync(BackOfficeDbContext db, BillingAccount a, DateTime now,
        CancellationToken ct)
    {
        var plan = a.PlanCode is null ? null : await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Code == a.PlanCode, ct);
        var staffIds = new[] { a.AccountManagerId, a.SalesRepId }.Where(x => x != null).Select(x => x!.Value).Distinct().ToList();
        var names = await StaffNamesAsync(db, staffIds, ct);
        StaffRefDto? Ref(Guid? sid) => sid is { } s ? new StaffRefDto(s, names.GetValueOrDefault(s, "Former staff member")) : null;

        var contacts = (await db.Set<CustomerContact>().AsNoTracking().Where(c => c.AccountId == a.Id && !c.IsArchived)
            .ToListAsync(ct)).OrderByDescending(c => c.IsPrimary).ThenBy(c => c.Name).Select(ContactDtoOf).ToList();
        var primary = contacts.FirstOrDefault(c => c.IsPrimary);
        var owner = contacts.FirstOrDefault(c => c.Role == ContactRoles.Owner);

        var price = plan is null ? 0 : BillingMath.ChargeExGst(a, plan, now);
        var subscription = new SubscriptionSummaryDto(a.Status, a.PlanCode, plan?.Name, a.Interval, a.Places, price,
            a.CurrentPeriodEndUtc, a.CancelAtPeriodEnd, a.PaymentMethodLabel, a.StripeSubscriptionId is not null,
            $"#/billing/accounts/{a.Id}");

        var onTrial = BillingStatuses.TrialStatuses.Contains(a.Status);
        int? daysLeft = onTrial && a.TrialEndsUtc is { } ends ? Math.Max(0, (int)Math.Ceiling((ends - now).TotalDays)) : null;
        var trial = new TrialSummaryDto(a.Status, onTrial, a.TrialStartedUtc ?? (onTrial ? a.CreatedUtc : null),
            a.TrialEndsUtc, daysLeft, Ref(a.SalesRepId), a.OnboardingPercent, a.LastActiveUtc);

        var tickets = db.SupportTickets.AsNoTracking().Where(t => t.PracticeId == a.PracticeId);
        var openCount = await OpenTickets(db).CountAsync(t => t.PracticeId == a.PracticeId, ct);
        var totalCount = await tickets.CountAsync(ct);
        var recentRows = await tickets.OrderByDescending(t => t.CreatedUtc).Take(TimelineLimit)
            .Select(t => new { t.Id, t.Number, t.Subject, t.Status, t.CreatedUtc, t.UpdatedUtc }).ToListAsync(ct);
        var recent = recentRows.Select(t => new TicketBriefDto(t.Id, TicketNumbers.Format(t.Number), t.Subject, t.Status,
            t.CreatedUtc, t.UpdatedUtc, $"#/support/tickets/{t.Id}")).ToList();
        var support = new SupportSummaryDto(openCount, totalCount, recent.FirstOrDefault(), recent.Take(20).ToList(), "#/support");

        var timeline = new List<TimelineItemDto>();
        timeline.AddRange(recent.Select(t => new TimelineItemDto("ticket", t.CreatedUtc, $"Ticket {t.Number} raised",
            t.Subject, null, t.Link)));

        var accountText = a.Id.ToString();
        var practiceText = a.PracticeId.ToString();
        var events = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Target != null && (e.Target.Contains(accountText) || e.Target.Contains(practiceText)) &&
                        e.Action != CustomerAuditActions.NoteAdd)
            .OrderByDescending(e => e.Id).Take(TimelineLimit).ToListAsync(ct);
        timeline.AddRange(events.Select(e => new TimelineItemDto(KindOf(e.Action), e.OccurredUtc, TitleOf(e), e.Detail,
            e.ActorName, null)));

        var notes = await db.Set<CustomerNote>().AsNoTracking().Where(n => n.AccountId == a.Id)
            .OrderByDescending(n => n.CreatedUtc).Take(TimelineLimit).ToListAsync(ct);
        timeline.AddRange(notes.Select(n => new TimelineItemDto("note", n.CreatedUtc, "Note", n.Text, n.StaffName, null)));

        var merged = timeline.OrderByDescending(x => x.WhenUtc).Take(TimelineLimit).ToList();

        return new CustomerDetailDto(a.Id, a.PracticeId, a.OrgNumber, OrgNumbers.Format(a.OrgNumber), a.PracticeName,
            a.Specialty, a.Locations, a.Status, a.PlanCode, plan?.Name, a.Interval, a.Places, a.CreatedUtc,
            Ref(a.AccountManagerId), Ref(a.SalesRepId), owner, primary, contacts, subscription, trial, support, merged);
    }

    private static string KindOf(string action) =>
        action.StartsWith("customer.contact.", StringComparison.Ordinal) ? "contact"
        : action == CustomerAuditActions.Profile ? "profile"
        : action.StartsWith("billing.", StringComparison.Ordinal) ? "billing"
        : "activity";

    private static string TitleOf(AuditEvent e)
    {
        var title = e.Action switch
        {
            CustomerAuditActions.ContactAdd => "Contact added",
            CustomerAuditActions.ContactUpdate => "Contact changed",
            CustomerAuditActions.ContactArchive => "Contact archived",
            CustomerAuditActions.Profile => "Profile changed",
            BillingAuditActions.ExtendTrial => "Trial extended",
            BillingAuditActions.LegacyPrice => "Legacy price applied",
            BillingAuditActions.CancelAtPeriodEnd => "Set to cancel at period end",
            BillingAuditActions.Resume => "Subscription resumed",
            BillingAuditActions.CheckoutLink => "Checkout link made",
            BillingAuditActions.Webhook => "Stripe update",
            "practice-access.start" => "Password reset started",
            "practice-access.check" => "Caller check recorded",
            "practice-access.code.sent" => "Verification code emailed to the owner",
            "practice-access.code.verify" => "Verification code checked",
            "practice-access.approval.requested" => "Password reset needs approval",
            "practice-access.approve" => "Password reset approved",
            "practice-access.link.sent" => "Password reset link sent by Kavanii",
            "practice-access.resend" => "Password reset link sent again",
            "practice-access.revoke" => "Password reset link revoked",
            "call.answered" => "Call answered",
            "call.missed" => "Missed call",
            "call.ticket" => "Ticket made from a call",
            "call.verified" => "Caller verified",
            "call.outbound" => "Outbound call",
            "call.outcome" => "Call outcome recorded",
            "call.transfer" => "Call transferred",
            "call.ai-outbound" => "Outbound AI call",
            _ => e.Action,
        };
        return e.Status == AuditStatus.Success ? title : $"{title} ({e.Status})";
    }

    // ---------- Profile ----------

    private static async Task<IResult> Profile(Guid id, ProfileRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await AccountAsync(db, id, ct);
        if (a is null) return NotFound();
        if (request is null) return Bad("Send the profile to save.");

        var specialty = (request.Specialty ?? "").Trim();
        if (specialty.Length > 100) return Bad("The specialty can be up to 100 characters.");
        if (request.Locations is < 0 or > 1000) return Bad("Locations must be a number from 0 to 1,000.");
        if (request.AccountManagerId is { } managerId &&
            !await db.StaffUsers.Where(Perms.Any(Perms.CustomersView)).AnyAsync(s => s.Id == managerId && s.IsActive, ct))
            return Bad("Choose an active staff member as account manager.");

        var changed = new List<string>();
        var newSpecialty = specialty.Length == 0 ? null : specialty;
        if (newSpecialty != a.Specialty)
        {
            changed.Add($"specialty {a.Specialty ?? "none"} to {newSpecialty ?? "none"}");
            a.Specialty = newSpecialty;
        }
        if (request.Locations != a.Locations)
        {
            changed.Add($"locations {a.Locations?.ToString() ?? "unknown"} to {request.Locations?.ToString() ?? "unknown"}");
            a.Locations = request.Locations;
        }
        if (request.AccountManagerId != a.AccountManagerId)
        {
            var ids = new[] { a.AccountManagerId, request.AccountManagerId }.Where(x => x != null).Select(x => x!.Value).ToList();
            var names = await StaffNamesAsync(db, ids, ct);
            string Name(Guid? sid) => sid is { } s ? names.GetValueOrDefault(s, "former staff member") : "none";
            changed.Add($"account manager {Name(a.AccountManagerId)} to {Name(request.AccountManagerId)}");
            a.AccountManagerId = request.AccountManagerId;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        if (changed.Count > 0)
        {
            a.UpdatedUtc = now;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, CustomerAuditActions.Profile, Target(a), AuditStatus.Success,
                "Changed " + string.Join("; ", changed) + ".");
        }
        return Results.Ok(await DetailAsync(db, a, now, ct));
    }

    // ---------- Contacts ----------

    private static ContactDto ContactDtoOf(CustomerContact c) => new(c.Id, c.Name, c.Email, c.Phone, c.Role,
        ContactRoles.Label(c.Role), c.IsPrimary, c.Notes, c.CreatedUtc, c.UpdatedUtc, c.IsArchived);

    private static async Task<IResult> Contacts(Guid id, BackOfficeDbContext db, bool? archived,
        global::Kavanii.BackOffice.Api.Kavanii.KavaniiServiceClient kavanii, TimeProvider clock, ILoggerFactory loggers, CancellationToken ct)
    {
        if (!await db.BillingAccounts.AnyAsync(a => a.Id == id, ct)) return NotFound();
        // A customer with no contacts yet starts with the owners it registered with in Kavanii.
        await RegisteredContacts.FillEmptyAsync(db, kavanii, id, clock.GetUtcNow().UtcDateTime,
            loggers.CreateLogger("Customers"), ct);
        var query = db.Set<CustomerContact>().AsNoTracking().Where(c => c.AccountId == id);
        if (archived != true) query = query.Where(c => !c.IsArchived);
        var rows = await query.ToListAsync(ct);
        return Results.Ok(new
        {
            items = rows.OrderBy(c => c.IsArchived).ThenByDescending(c => c.IsPrimary).ThenBy(c => c.Name)
                .Select(ContactDtoOf).ToList(),
        });
    }

    /// <summary>Checks and copies the request onto the contact. Null when it's fine, else the message.</summary>
    private static string? Apply(ContactRequest request, CustomerContact c)
    {
        var name = (request.Name ?? "").Trim();
        if (name.Length is 0 or > 200) return "Enter the contact's name (up to 200 characters).";

        var email = (request.Email ?? "").Trim().ToLowerInvariant();
        if (email.Length > 254) return "The email address can be up to 254 characters.";
        if (email.Length > 0 && !SupportText.LooksLikeEmail(email)) return "That email address doesn't look right.";

        var phone = (request.Phone ?? "").Trim();
        if (phone.Length > 40) return "The phone number can be up to 40 characters.";
        var digits = PhoneNumbers.Normalise(phone);
        if (phone.Length > 0 && digits is not { Length: >= MinLookupDigits and <= 15 })
            return "That phone number doesn't look right. Use a format like 0412 345 678 or +61 412 345 678.";

        var role = (request.Role ?? ContactRoles.Other).Trim().ToLowerInvariant();
        if (!ContactRoles.IsValid(role)) return "Role must be owner, practice-manager, billing or other.";

        var notes = (request.Notes ?? "").Trim();
        if (notes.Length > MaxContactNotes) return $"Contact notes can be up to {MaxContactNotes:N0} characters.";

        c.Name = name;
        c.Email = email.Length == 0 ? null : email;
        c.Phone = phone.Length == 0 ? null : phone;
        c.PhoneDigits = digits;
        c.Role = role;
        c.Notes = notes.Length == 0 ? null : notes;
        return null;
    }

    /// <summary>Saves the contact; when it's to be primary, the old primary is cleared first in the same transaction.</summary>
    private static async Task<IResult?> SaveContactAsync(BackOfficeDbContext db, CustomerContact c, bool makePrimary,
        CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (makePrimary)
            {
                await db.Set<CustomerContact>().Where(x => x.AccountId == c.AccountId && x.IsPrimary && x.Id != c.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsPrimary, false), ct);
                c.IsPrimary = true;
            }
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return null;
        }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return Problem(StatusCodes.Status409Conflict,
                "Someone else changed this customer's primary contact at the same time. Reload and try again.");
        }
    }

    private static string Describe(CustomerContact c) =>
        $"{c.Name} ({ContactRoles.Label(c.Role)}){(c.IsPrimary ? ", primary" : "")}";

    private static async Task<IResult> AddContact(Guid id, ContactRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await AccountAsync(db, id, ct);
        if (a is null) return NotFound();
        if (request is null) return Bad("Send the contact's details.");
        var now = clock.GetUtcNow().UtcDateTime;
        var c = new CustomerContact { AccountId = a.Id, CreatedUtc = now, UpdatedUtc = now };
        if (Apply(request, c) is { } problem) return Bad(problem);

        var makePrimary = request.IsPrimary ??
                          !await db.Set<CustomerContact>().AnyAsync(x => x.AccountId == a.Id && x.IsPrimary, ct);
        db.Set<CustomerContact>().Add(c);
        if (await SaveContactAsync(db, c, makePrimary, ct) is { } conflict) return conflict;
        await audit.WriteStaffAsync(user, CustomerAuditActions.ContactAdd, Target(a), AuditStatus.Success,
            $"Added contact {Describe(c)}.");
        return Results.Ok(ContactDtoOf(c));
    }

    private static async Task<IResult> UpdateContact(Guid id, Guid contactId, ContactRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await AccountAsync(db, id, ct);
        if (a is null) return NotFound();
        var c = await db.Set<CustomerContact>().FirstOrDefaultAsync(x => x.Id == contactId && x.AccountId == id, ct);
        if (c is null) return ContactNotFound();
        if (c.IsArchived) return Problem(StatusCodes.Status409Conflict, "That contact is archived, so it can't be changed.");
        if (request is null) return Bad("Send the contact's details.");
        if (Apply(request, c) is { } problem) return Bad(problem);

        var makePrimary = request.IsPrimary == true && !c.IsPrimary;
        if (request.IsPrimary == false) c.IsPrimary = false;
        c.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        if (await SaveContactAsync(db, c, makePrimary, ct) is { } conflict) return conflict;
        await audit.WriteStaffAsync(user, CustomerAuditActions.ContactUpdate, Target(a), AuditStatus.Success,
            $"Changed contact {Describe(c)}.");
        return Results.Ok(ContactDtoOf(c));
    }

    private static async Task<IResult> ArchiveContact(Guid id, Guid contactId, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await AccountAsync(db, id, ct);
        if (a is null) return NotFound();
        var c = await db.Set<CustomerContact>().FirstOrDefaultAsync(x => x.Id == contactId && x.AccountId == id, ct);
        if (c is null) return ContactNotFound();
        if (!c.IsArchived)
        {
            var wasPrimary = c.IsPrimary;
            c.IsArchived = true;
            c.IsPrimary = false;
            c.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(ct);
            await audit.WriteStaffAsync(user, CustomerAuditActions.ContactArchive, Target(a), AuditStatus.Success,
                $"Archived contact {c.Name} ({ContactRoles.Label(c.Role)}){(wasPrimary ? ", was primary" : "")}.");
        }
        return Results.Ok(ContactDtoOf(c));
    }

    // ---------- Notes ----------

    private static async Task<IResult> Notes(Guid id, BackOfficeDbContext db, CancellationToken ct)
    {
        if (!await db.BillingAccounts.AnyAsync(a => a.Id == id, ct)) return NotFound();
        var rows = await db.Set<CustomerNote>().AsNoTracking().Where(n => n.AccountId == id)
            .OrderByDescending(n => n.CreatedUtc).Take(500).ToListAsync(ct);
        return Results.Ok(new { items = rows.Select(n => new NoteDto(n.Id, n.StaffId, n.StaffName, n.Text, n.CreatedUtc)) });
    }

    private static async Task<IResult> AddNote(Guid id, NoteRequest? request, ClaimsPrincipal user,
        BackOfficeDbContext db, AuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        var a = await AccountAsync(db, id, ct);
        if (a is null) return NotFound();
        var text = (request?.Text ?? "").Trim();
        if (text.Length == 0) return Bad("Write the note first.");
        if (text.Length > MaxNote) return Bad($"A note can be up to {MaxNote:N0} characters.");

        var note = new CustomerNote
        {
            AccountId = a.Id,
            StaffId = Guid.TryParse(user.FindFirst(StaffClaims.Subject)?.Value, out var sid) ? sid : Guid.Empty,
            StaffName = user.FindFirst(StaffClaims.Name)?.Value ?? "Kavanii staff",
            Text = text,
            CreatedUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.Set<CustomerNote>().Add(note);
        await db.SaveChangesAsync(ct);
        // Never the note's text: the audit log is read more widely than the customer record.
        await audit.WriteStaffAsync(user, CustomerAuditActions.NoteAdd, Target(a), AuditStatus.Success, "Note added.");
        return Results.Ok(new NoteDto(note.Id, note.StaffId, note.StaffName, note.Text, note.CreatedUtc));
    }

    // ---------- Phone lookup (Phase 3 contact centre) ----------

    /// <summary>
    /// Accounts with a business contact on this phone number. Caller ID is never proof of identity: numbers can be
    /// spoofed, shared or passed on, so a match only suggests who might be calling. Staff must still confirm who they're
    /// speaking to before discussing or changing the account.
    /// </summary>
    private static async Task<IResult> Lookup(string? phone, BackOfficeDbContext db, CancellationToken ct)
    {
        var digits = PhoneNumbers.Normalise(phone);
        if (digits is not { Length: >= MinLookupDigits })
            return Bad($"Enter a phone number with at least {MinLookupDigits} digits.");

        var matches = await db.Set<CustomerContact>().AsNoTracking()
            .Where(c => !c.IsArchived && c.PhoneDigits == digits)
            .Join(db.BillingAccounts.AsNoTracking(), c => c.AccountId, a => a.Id, (c, a) => new { c, a })
            .OrderBy(x => x.a.PracticeName).Take(20).ToListAsync(ct);

        foreach (var id in matches.Where(x => x.a.OrgNumber == null).Select(x => x.a.Id).Distinct())
            await OrgNumberAssigner.EnsureAsync(db, id, ct);
        var ids = matches.Select(x => x.a.Id).Distinct().ToList();
        var orgs = await db.BillingAccounts.AsNoTracking().Where(a => ids.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.OrgNumber, ct);
        var practiceIds = matches.Select(x => (Guid?)x.a.PracticeId).Distinct().ToList();
        var open = await OpenTickets(db).Where(t => practiceIds.Contains(t.PracticeId))
            .GroupBy(t => t.PracticeId).Select(x => new { x.Key, Count = x.Count() }).ToListAsync(ct);
        var openBy = open.ToDictionary(x => x.Key!.Value, x => x.Count);
        var plans = await db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code, p => p.Name, ct);

        var items = matches.Select(x =>
        {
            var org = orgs.GetValueOrDefault(x.a.Id);
            return new LookupMatchDto(x.a.Id, org, OrgNumbers.Format(org), x.a.PracticeName, x.a.PlanCode,
                x.a.PlanCode is { } pc && plans.TryGetValue(pc, out var pn) ? pn : null, x.a.Status,
                openBy.GetValueOrDefault(x.a.PracticeId), x.c.Name, ContactRoles.Label(x.c.Role));
        }).ToList();
        return Results.Ok(new { items, note = "Caller ID isn't proof of identity. Confirm who you're speaking to." });
    }
}
