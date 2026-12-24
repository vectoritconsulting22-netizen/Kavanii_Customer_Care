using System.Net;
using System.Net.Http.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Kavanii;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// A practice deleted in Kavanii disappears from the Back Office on the next sync: hidden, with its history kept, and
/// shown again if Kavanii lists it again. Only a practice Kavanii listed before and now answers 404 for is removed.
/// </summary>
public class PracticeRemovedSyncTests
{
    private static BackOfficeFactory Factory(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    private static async Task<KavaniiSyncResult> Sync(BackOfficeFactory factory)
    {
        var staff = await factory.SignedInClient(StaffRole.Admin);
        var response = await staff.PostAsync("/api/billing/sync-kavanii", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<KavaniiSyncResult>())!;
    }

    private static Task<BillingAccount?> Visible(BackOfficeFactory factory, Guid practiceId) =>
        factory.WithDb(db => db.BillingAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.PracticeId == practiceId));

    private static Task<BillingAccount> Stored(BackOfficeFactory factory, Guid practiceId) =>
        factory.WithDb(db => db.BillingAccounts.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.PracticeId == practiceId));

    [Fact]
    public async Task A_practice_deleted_in_kavanii_is_hidden_and_comes_back_if_kavanii_lists_it_again()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var keep = new StubKavanii.Practice(Guid.NewGuid(), "Staying Practice", "trial");
        var gone = new StubKavanii.Practice(Guid.NewGuid(), "Deleted Practice", "trial");
        kavanii.Practices.Add(keep);
        kavanii.Practices.Add(gone);
        await Sync(factory);
        Assert.NotNull(await Visible(factory, gone.PracticeId));

        kavanii.Practices.Remove(gone);
        var result = await Sync(factory);

        Assert.Equal(1, result.Removed);
        Assert.Null(await Visible(factory, gone.PracticeId));
        Assert.NotNull((await Stored(factory, gone.PracticeId)).RemovedFromKavaniiUtc);
        Assert.NotNull(await Visible(factory, keep.PracticeId));

        // Sync again: nothing more happens, and it is never added a second time.
        Assert.Equal(0, (await Sync(factory)).Removed);

        kavanii.Practices.Add(gone);
        result = await Sync(factory);
        Assert.Equal(1, result.Restored);
        Assert.Equal(0, result.Created);
        Assert.Null((await Visible(factory, gone.PracticeId))!.RemovedFromKavaniiUtc);
    }

    [Fact]
    public async Task An_account_kavanii_never_listed_is_left_alone()
    {
        // For example a website sign-up still waiting for Kavanii to make its practice.
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var waiting = await factory.SeedAccount(a => a.Status = BillingStatuses.PendingActivation);
        kavanii.Practices.Add(new StubKavanii.Practice(Guid.NewGuid(), "Other Practice", "trial"));

        var result = await Sync(factory);

        Assert.Equal(0, result.Removed);
        Assert.NotNull(await Visible(factory, waiting.PracticeId));
    }

    [Fact]
    public async Task Nothing_is_removed_when_kavanii_lists_no_practices_at_all()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var practice = new StubKavanii.Practice(Guid.NewGuid(), "Listed Practice", "trial");
        kavanii.Practices.Add(practice);
        await Sync(factory);

        kavanii.Practices.Clear();
        var result = await Sync(factory);

        Assert.Equal(0, result.Removed);
        Assert.NotNull(await Visible(factory, practice.PracticeId));
    }

    [Fact]
    public async Task Updates_for_a_removed_practice_wait_instead_of_failing_against_kavanii()
    {
        var kavanii = new StubKavanii();
        using var factory = Factory(kavanii);
        var keep = new StubKavanii.Practice(Guid.NewGuid(), "Staying Practice", "trial");
        var gone = new StubKavanii.Practice(Guid.NewGuid(), "Deleted Practice", "trial");
        kavanii.Practices.Add(keep);
        kavanii.Practices.Add(gone);
        await Sync(factory);
        kavanii.Practices.Remove(gone);
        await Sync(factory);

        var sent = await factory.WithDb(async db =>
        {
            var sender = new KavaniiOutboxSender(db, factory.Services.GetRequiredService<KavaniiServiceClient>(),
                TimeProvider.System, NullLogger<KavaniiOutboxSender>.Instance);
            await sender.SendDueAsync(CancellationToken.None);
            return await db.KavaniiOutbox.AsNoTracking().Where(o => o.PracticeId == gone.PracticeId).ToListAsync();
        });

        Assert.NotEmpty(sent);
        Assert.All(sent, o => Assert.Equal(0, o.Attempts));
    }
}
