using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Billing;
using Kavanii.BackOffice.Api.Dashboard;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;

namespace Kavanii.BackOffice.Tests;

/// <summary>GET /api/dashboard: the numbers for a known set of accounts and tickets, and who sees money.</summary>
public sealed class DashboardTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>A fresh database with a known mix of accounts, tickets and outbox rows.</summary>
    private static async Task<BackOfficeFactory> Seeded()
    {
        var factory = new BackOfficeFactory();
        var now = DateTime.UtcNow;

        // Paying: $40 monthly, $850 a year ($70.83 a month), $130 monthly past due.
        await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active; a.PlanCode = "KAV101"; a.Specialty = "Physiotherapy";
            a.CreatedUtc = now.AddDays(-60); a.TrialEndsUtc = now.AddDays(-30);
        });
        await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Active; a.PlanCode = "KAV102"; a.Interval = BillingIntervals.Year;
            a.Specialty = "Physiotherapy"; a.CreatedUtc = now.AddDays(-60); a.TrialEndsUtc = now.AddDays(-30);
        });
        await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.PastDue; a.PlanCode = "KAV105"; a.CreatedUtc = now.AddDays(-60);
            a.TrialEndsUtc = null;
        });
        // Cancelled 10 days ago (churn) and 40 days ago (before the window).
        await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Cancelled; a.PlanCode = "KAV101"; a.CreatedUtc = now.AddDays(-100);
            a.CancelledUtc = now.AddDays(-10); a.TrialEndsUtc = null;
        });
        await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.Cancelled; a.PlanCode = "KAV101"; a.CreatedUtc = now.AddDays(-100);
            a.CancelledUtc = now.AddDays(-40); a.TrialEndsUtc = null;
        });
        // Trials: one ends this week, one later; one ran out without converting.
        await factory.SeedAccount(a => a.TrialEndsUtc = now.AddDays(3));
        await factory.SeedAccount(a => a.TrialEndsUtc = now.AddDays(20));
        await factory.SeedAccount(a =>
        {
            a.Status = BillingStatuses.TrialExpired; a.TrialEndsUtc = now.AddDays(-20); a.CreatedUtc = now.AddDays(-34);
        });

        await factory.WithDb(async db =>
        {
            long number = 9000;
            async Task Ticket(string status, params (string from, string visibility, double hoursAgo)[] messages)
            {
                var t = new SupportTicket
                {
                    Number = ++number, Subject = "Test ticket", Status = status,
                    CreatedUtc = now.AddDays(-1), UpdatedUtc = now,
                };
                db.SupportTickets.Add(t);
                await db.SaveChangesAsync();
                foreach (var (from, visibility, hoursAgo) in messages)
                {
                    db.SupportMessages.Add(new SupportMessage
                    {
                        TicketId = t.Id, From = from, Visibility = visibility, AuthorName = "Someone", Text = "Hello",
                        CreatedUtc = now.AddHours(-hoursAgo),
                    });
                    await db.SaveChangesAsync();
                }
            }

            const string pub = MessageVisibility.Public;
            // Waiting on us: the customer spoke last, 5 hours ago.
            await Ticket(TicketStatuses.Open, (MessageFrom.Customer, pub, 5));
            // We replied an hour ago.
            await Ticket(TicketStatuses.Pending, (MessageFrom.Customer, pub, 5), (MessageFrom.Support, pub, 1));
            // The customer spoke only an hour ago.
            await Ticket(TicketStatuses.Open, (MessageFrom.Customer, pub, 1));
            // Waiting on us: an internal note doesn't count as a reply.
            await Ticket(TicketStatuses.Open, (MessageFrom.Customer, pub, 6),
                (MessageFrom.Support, MessageVisibility.Internal, 1));
            // Solved: not open.
            await Ticket(TicketStatuses.Solved, (MessageFrom.Customer, pub, 10));

            db.KavaniiOutbox.Add(new KavaniiOutbox
            {
                PracticeId = Guid.NewGuid(), PayloadJson = "{}", Attempts = 3, LastError = "502 from Kavanii",
                NextAttemptUtc = now, CreatedUtc = now,
            });
            db.KavaniiOutbox.Add(new KavaniiOutbox
            {
                PracticeId = Guid.NewGuid(), PayloadJson = "{}", Attempts = 2, LastError = "timeout",
                NextAttemptUtc = now, CreatedUtc = now, SentUtc = now,
            });
            return await db.SaveChangesAsync();
        });
        return factory;
    }

    [Fact]
    public async Task Admin_sees_the_numbers_for_the_seeded_accounts_and_tickets()
    {
        using var factory = await Seeded();
        var d = await Json(await (await factory.SignedInClient(StaffRole.Admin)).GetAsync("/api/dashboard"));

        Assert.True(d.GetProperty("showsMoney").GetBoolean());
        var money = d.GetProperty("money");
        const long mrr = 4000 + 7083 + 13000; // 85000 / 12 = 7083.33
        Assert.Equal(mrr, money.GetProperty("mrrCents").GetInt64());
        Assert.Equal(mrr * 12, money.GetProperty("arrCents").GetInt64());
        Assert.Equal(3, money.GetProperty("payingAccounts").GetInt32());

        var failed = money.GetProperty("failedPayments");
        Assert.Equal(1, failed.GetProperty("count").GetInt32());
        Assert.Equal(13000, failed.GetProperty("mrrCents").GetInt64());

        var churn = money.GetProperty("churn");
        Assert.Equal(1, churn.GetProperty("cancelled").GetInt32());
        Assert.Equal(4, churn.GetProperty("activeAtStart").GetInt32());
        Assert.Equal(25.0m, churn.GetProperty("ratePercent").GetDecimal());
        Assert.StartsWith("Approximate", churn.GetProperty("note").GetString());

        var conversion = money.GetProperty("trialConversion");
        Assert.Equal(2, conversion.GetProperty("converted").GetInt32());
        Assert.Equal(3, conversion.GetProperty("leftTrial").GetInt32());
        Assert.Equal(66.7m, conversion.GetProperty("ratePercent").GetDecimal());

        var gst = money.GetProperty("gst");
        var expected = DashboardEndpoints.Gst(mrr, d.GetProperty("generatedUtc").GetDateTime().ToUniversalTime());
        Assert.Equal(expected.EstimatedCents, gst.GetProperty("estimatedCents").GetInt64());
        Assert.True(gst.GetProperty("estimated").GetBoolean());

        Assert.Equal(2, d.GetProperty("customers").GetProperty("activeTrials").GetInt32());
        Assert.Equal(1, d.GetProperty("customers").GetProperty("trialsEndingIn7Days").GetInt32());
        Assert.Equal(4, d.GetProperty("support").GetProperty("openTickets").GetInt32());
        Assert.Equal(2, d.GetProperty("support").GetProperty("waitingOnUs").GetInt32());

        var plans = d.GetProperty("revenueByPlan").EnumerateArray()
            .ToDictionary(p => p.GetProperty("code").GetString()!);
        Assert.Equal(1, plans["KAV101"].GetProperty("accounts").GetInt32());
        Assert.Equal(4000, plans["KAV101"].GetProperty("mrrCents").GetInt64());
        Assert.Equal(7083, plans["KAV102"].GetProperty("mrrCents").GetInt64());
        Assert.Equal(13000, plans["KAV105"].GetProperty("mrrCents").GetInt64());
        Assert.Equal(mrr, plans.Values.Sum(p => p.GetProperty("mrrCents").GetInt64()));

        var specialties = d.GetProperty("bySpecialty").EnumerateArray()
            .Select(s => (s.GetProperty("specialty").GetString(), s.GetProperty("accounts").GetInt32(),
                s.GetProperty("mrrCents").GetInt64()))
            .ToList();
        Assert.Equal([("Not set", 1, 13000L), ("Physiotherapy", 2, 11083L)], specialties);

        var attention = d.GetProperty("attention").EnumerateArray()
            .ToDictionary(a => a.GetProperty("key").GetString()!);
        Assert.Equal(1, attention["failed-payments"].GetProperty("count").GetInt32());
        Assert.Equal("#/billing", attention["failed-payments"].GetProperty("link").GetString());
        Assert.Equal(1, attention["trials-ending"].GetProperty("count").GetInt32());
        Assert.Equal("#/trials", attention["trials-ending"].GetProperty("link").GetString());
        Assert.Equal(2, attention["waiting-on-us"].GetProperty("count").GetInt32());
        Assert.Equal("#/support", attention["waiting-on-us"].GetProperty("link").GetString());
        Assert.Equal(1, attention["kavanii-outbox"].GetProperty("count").GetInt32());
        Assert.Equal("#/billing", attention["kavanii-outbox"].GetProperty("link").GetString());
    }

    [Fact]
    public async Task Support_gets_no_money_figures_and_Technical_gets_nothing()
    {
        using var factory = await Seeded();

        var support = await Json(await (await factory.SignedInClient(StaffRole.Support)).GetAsync("/api/dashboard"));
        Assert.False(support.GetProperty("showsMoney").GetBoolean());
        Assert.Equal(JsonValueKind.Null, support.GetProperty("money").ValueKind);
        Assert.Equal(JsonValueKind.Null, support.GetProperty("revenueByPlan").ValueKind);
        Assert.Equal(JsonValueKind.Null, support.GetProperty("bySpecialty").ValueKind);
        Assert.Equal(2, support.GetProperty("customers").GetProperty("activeTrials").GetInt32());
        Assert.Equal(2, support.GetProperty("support").GetProperty("waitingOnUs").GetInt32());
        Assert.Equal(["trials-ending", "waiting-on-us"],
            support.GetProperty("attention").EnumerateArray().Select(a => a.GetProperty("key").GetString()));
        Assert.DoesNotContain("mrr", (await (await factory.SignedInClient(StaffRole.Support))
            .GetStringAsync("/api/dashboard")).ToLowerInvariant());

        foreach (var role in new[] { StaffRole.Sales, StaffRole.Billing, StaffRole.PlatformOwner })
        {
            var d = await Json(await (await factory.SignedInClient(role)).GetAsync("/api/dashboard"));
            Assert.True(d.GetProperty("showsMoney").GetBoolean());
            Assert.Equal(24083, d.GetProperty("money").GetProperty("mrrCents").GetInt64());
        }

        Assert.Equal(HttpStatusCode.Forbidden,
            (await (await factory.SignedInClient(StaffRole.Technical)).GetAsync("/api/dashboard")).StatusCode);
    }
}
