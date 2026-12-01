using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>Phase 2 service desk: statuses and what Kavanii sees, numbering, SLA, assignment, auto-close, reopening.</summary>
public sealed class SupportServiceDeskTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private async Task<(Guid Practice, HttpClient Customer, Guid TicketId, string Number)> RaiseAsync(
        BackOfficeFactory? f = null, string subject = "Can't print invoices")
    {
        f ??= factory;
        var practice = Guid.NewGuid();
        var client = await f.SupportServiceClient(Guid.NewGuid());
        var created = await Json(await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets",
            SupportServiceApiTests.NewTicket(subject)));
        return (practice, client, created.GetProperty("id").GetGuid(), created.GetProperty("number").GetString()!);
    }

    private static async Task<T> WithDesk<T>(BackOfficeFactory f, Func<SupportDesk, Task<T>> action)
    {
        await using var scope = f.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<SupportDesk>());
    }

    private static Task<SupportTicket> Ticket(BackOfficeFactory f, Guid id) =>
        f.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == id));

    // ---------- Statuses and Kavanii ----------

    [Theory]
    [InlineData("new", "open")]
    [InlineData("assigned", "open")]
    [InlineData("acknowledged", "open")]
    [InlineData("in-progress", "open")]
    [InlineData("pending-technical", "open")]
    [InlineData("pending-third-party", "open")]
    [InlineData("escalated", "open")]
    [InlineData("reopened", "open")]
    [InlineData("pending-customer", "pending")]
    [InlineData("resolved", "solved")]
    [InlineData("customer-confirmation", "solved")]
    [InlineData("closed", "closed")]
    [InlineData("duplicate", "closed")]
    [InlineData("open", "open")]
    [InlineData("pending", "pending")]
    [InlineData("solved", "solved")]
    public void Every_status_becomes_one_of_kavaniis_four(string desk, string kavanii)
    {
        Assert.Equal(kavanii, TicketStatuses.ForKavanii(desk));
        Assert.Contains(desk, TicketStatuses.FromKavanii(kavanii));
    }

    [Fact]
    public void Every_desk_status_maps_into_the_contract()
    {
        foreach (var s in TicketStatuses.All) Assert.Contains(TicketStatuses.ForKavanii(s), TicketStatuses.KavaniiStatuses);
        Assert.Equal(TicketStatuses.InProgress, TicketStatuses.Upgrade("open", assigned: true));
        Assert.Equal(TicketStatuses.New, TicketStatuses.Upgrade("open", assigned: false));
        Assert.Equal(TicketStatuses.PendingCustomer, TicketStatuses.Upgrade("pending", false));
        Assert.Equal(TicketStatuses.Resolved, TicketStatuses.Upgrade("solved", false));
        Assert.Equal(TicketStatuses.Closed, TicketStatuses.Upgrade("closed", false));
    }

    [Fact]
    public async Task Kavanii_only_ever_sees_open_pending_solved_or_closed()
    {
        var (practice, customer, id, _) = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);

        var staffView = await Json(await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "pending-technical" }));
        Assert.Equal("pending-technical", staffView.GetProperty("status").GetString());
        Assert.Equal("open", staffView.GetProperty("kavaniiStatus").GetString());
        var seen = await Json(await customer.GetAsync($"/api/v1/practices/{practice}/tickets/{id}"));
        Assert.Equal("open", seen.GetProperty("status").GetString());
        // Open to open: Kavanii isn't told about a change it can't see.
        Assert.Equal(0, await factory.WithDb(db => db.SupportOutbox.CountAsync(o => o.TicketId == id && o.PayloadJson.Contains("ticket.status"))));

        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "customer-confirmation" });
        seen = await Json(await customer.GetAsync($"/api/v1/practices/{practice}/tickets/{id}"));
        Assert.Equal("solved", seen.GetProperty("status").GetString());
        var list = await Json(await customer.GetAsync($"/api/v1/practices/{practice}/tickets?status=solved"));
        Assert.Single(list.GetProperty("items").EnumerateArray());

        var events = await factory.WithDb(db => db.SupportOutbox.AsNoTracking()
            .Where(o => o.TicketId == id && o.Kind == OutboxKinds.TicketEvent).ToListAsync());
        var ev = Assert.Single(events);
        Assert.Equal("solved", JsonDocument.Parse(ev.PayloadJson).RootElement.GetProperty("status").GetString());

        // Every event the desk queued carries one of the four.
        var all = await factory.WithDb(db => db.SupportOutbox.AsNoTracking().Where(o => o.Kind == OutboxKinds.TicketEvent)
            .Select(o => o.PayloadJson).ToListAsync());
        Assert.All(all, p => Assert.Contains(JsonDocument.Parse(p).RootElement.GetProperty("status").GetString(),
            TicketStatuses.KavaniiStatuses));
    }

    [Fact]
    public async Task A_customer_reply_reopens_a_resolved_or_pending_ticket()
    {
        var (practice, customer, id, _) = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "resolved" });

        var reply = await Json(await customer.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{id}/replies",
            new { text = "Still broken, sorry." }));
        Assert.Equal("open", reply.GetProperty("status").GetString());
        var t = await Ticket(factory, id);
        Assert.Equal(TicketStatuses.Reopened, t.Status);
        Assert.Equal(1, t.ReopenedCount);
        Assert.Null(t.ResolvedUtc);

        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "pending-customer" });
        Assert.NotNull((await Ticket(factory, id)).SlaPausedUtc);
        await customer.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{id}/replies", new { text = "Here's more detail." });
        t = await Ticket(factory, id);
        Assert.Equal(TicketStatuses.Reopened, t.Status);
        Assert.Null(t.SlaPausedUtc);
        Assert.Equal(1, t.ReopenedCount);

        // Closed (or a duplicate) still refuses replies.
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "duplicate" });
        Assert.Equal(HttpStatusCode.Conflict, (await customer.PostAsJsonAsync(
            $"/api/v1/practices/{practice}/tickets/{id}/replies", new { text = "Hello?" })).StatusCode);
    }

    [Fact]
    public async Task The_customer_confirms_or_it_closes_itself_after_7_days()
    {
        var (practice, customer, confirmed, _) = await RaiseAsync();
        var (_, _, silent, _) = await RaiseAsync();
        var (_, _, recent, _) = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);

        Assert.Equal(HttpStatusCode.Conflict,
            (await customer.PostAsync($"/api/v1/practices/{practice}/tickets/{confirmed}/confirm", null)).StatusCode);
        foreach (var id in new[] { confirmed, silent, recent })
            await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "customer-confirmation" });

        var done = await Json(await customer.PostAsync($"/api/v1/practices/{practice}/tickets/{confirmed}/confirm", null));
        Assert.Equal("closed", done.GetProperty("status").GetString());
        Assert.False(done.GetProperty("canReply").GetBoolean());
        var rated = await customer.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{confirmed}/rating", new { score = 5, comment = "Quick fix" });
        Assert.Equal(HttpStatusCode.OK, rated.StatusCode);
        Assert.Equal(5, (await Ticket(factory, confirmed)).CsatScore);
        Assert.Equal(HttpStatusCode.BadRequest, (await customer.PostAsJsonAsync(
            $"/api/v1/practices/{practice}/tickets/{confirmed}/rating", new { score = 9 })).StatusCode);

        // Eight days in Customer confirmation with no reply closes it; three days doesn't.
        await factory.WithDb(async db =>
        {
            (await db.SupportTickets.SingleAsync(t => t.Id == silent)).ResolvedUtc = DateTime.UtcNow.AddDays(-8);
            (await db.SupportTickets.SingleAsync(t => t.Id == recent)).ResolvedUtc = DateTime.UtcNow.AddDays(-3);
            return await db.SaveChangesAsync();
        });
        await WithDesk(factory, d => d.AutoCloseConfirmedAsync(CancellationToken.None));
        var closed = await Ticket(factory, silent);
        Assert.Equal(TicketStatuses.Closed, closed.Status);
        Assert.NotNull(closed.CsatInvitedUtc);
        Assert.Equal(TicketStatuses.CustomerConfirmation, (await Ticket(factory, recent)).Status);
        var ev = await factory.WithDb(db => db.SupportOutbox.AsNoTracking()
            .Where(o => o.TicketId == silent && o.Kind == OutboxKinds.TicketEvent).OrderBy(o => o.Id).ToListAsync());
        Assert.Equal("closed", JsonDocument.Parse(ev[^1].PayloadJson).RootElement.GetProperty("status").GetString());
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(a =>
            a.Action == SupportAuditActions.AutoClose && a.Target!.Contains(silent.ToString()))));
    }

    // ---------- Numbering ----------

    [Fact]
    public void References_follow_the_format_and_start_again_each_year()
    {
        Assert.Equal("KAV-2026-000001", TicketNumbers.Render(null, 2026, 1));
        Assert.Equal(123, TicketNumbers.SequenceOf("KAV-2026-000123", null, 2026));
        Assert.Null(TicketNumbers.SequenceOf("KAV-2025-000123", null, 2026));
        Assert.Null(TicketNumbers.SequenceOf("KAV-1001", null, 2026));
        Assert.Equal("HD26-0042", TicketNumbers.Render("HD{yy}-{0000}", 2026, 42));
        Assert.Equal(1001, TicketNumbers.Parse("KAV-1001"));
        Assert.Null(TicketNumbers.Parse("KAV-2026-000123"));
    }

    [Fact]
    public async Task New_tickets_get_yearly_references_and_old_tickets_keep_theirs()
    {
        var (_, _, _, number) = await RaiseAsync();
        Assert.Matches(new Regex(@"^KAV-\d{4}-\d{6}$"), number);

        // Two tickets in one year, one in the next: the sequence starts again.
        async Task<string> InYear(int year) => await WithDesk(factory, async d =>
            (await d.CreateAsync(new SupportTicket
            {
                Subject = "Year " + year, Source = TicketSources.Email, RequesterEmail = "a@clinic.test",
                CreatedUtc = new DateTime(year, 6, 1, 0, 0, 0, DateTimeKind.Utc),
            }, null, [], CancellationToken.None)).NumberText);
        Assert.Equal("KAV-2031-000001", await InYear(2031));
        Assert.Equal("KAV-2031-000002", await InYear(2031));
        Assert.Equal("KAV-2032-000001", await InYear(2032));

        // A ticket from before (status open, no reference) is upgraded and keeps KAV-{Number}; search finds both shapes.
        var legacyNumber = await factory.WithDb(async db =>
        {
            var n = (await db.SupportTickets.MaxAsync(t => (long?)t.Number) ?? 1000) + 1;
            db.SupportTickets.Add(new SupportTicket
            {
                Number = n, Subject = "Old one", Status = TicketStatuses.Open, Source = TicketSources.Email,
                CreatedUtc = DateTime.UtcNow.AddYears(-1), UpdatedUtc = DateTime.UtcNow.AddYears(-1),
            });
            db.SupportTickets.Add(new SupportTicket
            {
                Number = n + 1, Subject = "Old waiting", Status = TicketStatuses.Pending, Source = TicketSources.Email,
                CreatedUtc = DateTime.UtcNow.AddYears(-1), UpdatedUtc = DateTime.UtcNow.AddYears(-1),
            });
            await db.SaveChangesAsync();
            return n;
        });
        await factory.WithDb(db => SupportDataUpgrade.RunAsync(db, CancellationToken.None));
        await factory.WithDb(db => SupportDataUpgrade.RunAsync(db, CancellationToken.None)); // safe to run again
        var old = await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Number == legacyNumber));
        Assert.Equal($"KAV-{legacyNumber}", old.Reference);
        Assert.Equal(TicketStatuses.New, old.Status);
        Assert.Equal(TicketStatuses.PendingCustomer,
            (await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Number == legacyNumber + 1))).Status);

        var agent = await factory.SignedInClient(StaffRole.Support);
        var byOld = await Json(await agent.GetAsync($"/api/support/tickets?status=all&search=KAV-{legacyNumber}"));
        Assert.Contains(byOld.GetProperty("items").EnumerateArray(), i => i.GetProperty("number").GetString() == $"KAV-{legacyNumber}");
        var byNew = await Json(await agent.GetAsync($"/api/support/tickets?status=all&search={number}"));
        Assert.Contains(byNew.GetProperty("items").EnumerateArray(), i => i.GetProperty("number").GetString() == number);
    }

    // ---------- SLA ----------

    [Fact]
    public void Business_hours_skip_nights_and_weekends()
    {
        var sydney = SupportHours.Parse(SupportHours.Default);
        // Friday 4 Dec 2026, 4 pm Sydney (AEDT) = 05:00 UTC. 4 business hours: 2 on Friday, 2 on Monday, so Monday 10 am.
        var friday = new DateTime(2026, 12, 4, 5, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 6, 23, 0, 0, DateTimeKind.Utc), SlaClock.Add(friday, 240, sydney));
        // Raised on Saturday: the clock starts Monday 8 am.
        var saturday = new DateTime(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateTime(2026, 12, 6, 22, 0, 0, DateTimeKind.Utc), SlaClock.Add(saturday, 60, sydney));
        Assert.Equal(240, SlaClock.Between(friday, new DateTime(2026, 12, 6, 23, 0, 0, DateTimeKind.Utc), sydney));
        // 24x7 (S1): plain minutes.
        Assert.Equal(friday.AddMinutes(15), SlaClock.Add(friday, 15, null));
    }

    [Fact]
    public async Task Due_times_follow_severity_pause_while_pending_and_a_first_reply_is_recorded()
    {
        var (_, _, id, _) = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);
        var t = await Ticket(factory, id);
        Assert.Equal(TicketSeverities.S3, t.Severity); // medium impact
        Assert.Equal(t.CreatedUtc.AddMinutes(240), t.SlaResponseDueUtc); // the test hours are 24x7

        var s1 = await Json(await agent.PostAsJsonAsync($"/api/support/tickets/{id}/properties", new { severity = "S1" }));
        t = await Ticket(factory, id);
        Assert.Equal(t.CreatedUtc.AddMinutes(15), t.SlaResponseDueUtc);
        Assert.Equal(t.CreatedUtc.AddMinutes(240), t.SlaResolveDueUtc);
        Assert.InRange(s1.GetProperty("sla").GetProperty("responseMinutesLeft").GetInt32(), 13, 15);

        // Pending customer stops the clock; an hour later it starts again and the due times move an hour on.
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "pending-customer" });
        await factory.WithDb(async db =>
        {
            (await db.SupportTickets.SingleAsync(x => x.Id == id)).SlaPausedUtc = DateTime.UtcNow.AddMinutes(-60);
            return await db.SaveChangesAsync();
        });
        var paused = await Json(await agent.GetAsync($"/api/support/tickets/{id}"));
        Assert.Equal("paused", paused.GetProperty("sla").GetProperty("state").GetString());
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "in-progress" });
        t = await Ticket(factory, id);
        Assert.Null(t.SlaPausedUtc);
        Assert.InRange(t.SlaPausedMinutes, 59, 61);
        Assert.Equal(t.CreatedUtc.AddMinutes(15 + t.SlaPausedMinutes), t.SlaResponseDueUtc);

        Assert.Null(t.FirstResponseUtc);
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies", new { text = "Looking now.", @internal = true });
        Assert.Null((await Ticket(factory, id)).FirstResponseUtc);
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies", new { text = "Looking at it now." });
        Assert.NotNull((await Ticket(factory, id)).FirstResponseUtc);
    }

    [Fact]
    public async Task Overdue_and_due_soon_queues()
    {
        var (_, _, late, _) = await RaiseAsync();
        var (_, _, soon, _) = await RaiseAsync();
        await factory.WithDb(async db =>
        {
            var a = await db.SupportTickets.SingleAsync(x => x.Id == late);
            a.SlaResponseDueUtc = DateTime.UtcNow.AddMinutes(-5);
            var b = await db.SupportTickets.SingleAsync(x => x.Id == soon);
            b.SlaResponseDueUtc = DateTime.UtcNow.AddMinutes(20);
            return await db.SaveChangesAsync();
        });
        var agent = await factory.SignedInClient(StaffRole.Support);
        var overdue = await Json(await agent.GetAsync("/api/support/tickets?status=active&view=overdue&pageSize=200"));
        var ids = overdue.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(late, ids);
        Assert.DoesNotContain(soon, ids);
        var row = overdue.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetGuid() == late);
        Assert.Equal("overdue", row.GetProperty("sla").GetProperty("state").GetString());
        var dueSoon = await Json(await agent.GetAsync("/api/support/tickets?status=active&view=due-soon&pageSize=200"));
        ids = dueSoon.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(soon, ids);
        Assert.DoesNotContain(late, ids);
        // status=all still means every status.
        Assert.Equal(HttpStatusCode.OK, (await agent.GetAsync("/api/support/tickets?status=all&search=x&page=1&pageSize=5")).StatusCode);
    }

    // ---------- Assignment ----------

    [Fact]
    public async Task Rules_pick_the_least_busy_available_skilled_agent_and_every_decision_is_kept()
    {
        using var f = new BackOfficeFactory();
        var admin = await f.SignedInClient(StaffRole.Admin);
        var busy = await f.SeedStaff(StaffRole.Support);
        var free = await f.SeedStaff(StaffRole.Support);
        var away = await f.SeedStaff(StaffRole.Support);
        var unskilled = await f.SeedStaff(StaffRole.Support);
        foreach (var s in new[] { busy, free, away })
            Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/support/team/{s.Id}", new
            {
                skills = new[] { "messaging" }, team = "Support", maxOpenTickets = 10,
                onLeaveUntilUtc = s == away ? DateTime.UtcNow.AddDays(5) : (DateTime?)null,
            })).StatusCode);
        await f.WithDb(async db =>
        {
            for (var i = 0; i < 2; i++)
                db.SupportTickets.Add(new SupportTicket
                {
                    Number = 900 + i, Reference = $"OLD-{i}", Subject = "Busy", Status = TicketStatuses.InProgress,
                    AssigneeId = busy.Id, Source = TicketSources.Email, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
                });
            return await db.SaveChangesAsync();
        });
        var rule = await admin.PostAsJsonAsync("/api/support/assignment-rules", new
        {
            name = "Messaging to the messaging group", category = "messaging", action = "team", team = "Support",
            skill = "messaging", method = "skill-workload",
        });
        Assert.Equal(HttpStatusCode.OK, rule.StatusCode);
        // Support can look at the rules but not change them.
        var support = await f.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync("/api/support/assignment-rules")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync("/api/support/assignment-rules", new { name = "x" })).StatusCode);

        var (_, _, sms, _) = await RaiseAsync(f, "SMS reminders aren't sending");
        var t = await Ticket(f, sms);
        Assert.Equal(free.Id, t.AssigneeId);
        Assert.Equal(TicketStatuses.Assigned, t.Status);
        Assert.Equal("Support", t.AssignedTeam);
        var decision = await f.WithDb(db => db.Set<AssignmentDecision>().AsNoTracking().SingleAsync(d => d.TicketId == sms));
        Assert.Equal(AssignmentKinds.Auto, decision.Kind);
        Assert.Equal("Messaging to the messaging group", decision.RuleName);
        Assert.Contains("on leave", decision.Candidates);
        Assert.Contains("2 open", decision.Candidates);
        var history = await Json(await support.GetAsync($"/api/support/tickets/{sms}/history"));
        Assert.Single(history.GetProperty("decisions").EnumerateArray());

        // No rule matches a billing question: it waits in the Unassigned queue, and that's recorded too.
        var (_, _, other, _) = await RaiseAsync(f, "Question about my invoice");
        Assert.Null((await Ticket(f, other)).AssigneeId);
        var none = await f.WithDb(db => db.Set<AssignmentDecision>().AsNoTracking().SingleAsync(d => d.TicketId == other));
        Assert.Null(none.ChosenStaffId);
        Assert.Contains("Unassigned", none.Reason);
        var unassigned = await Json(await support.GetAsync("/api/support/tickets?view=unassigned"));
        Assert.Contains(unassigned.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetGuid() == other);

        // The owner goes on leave: their ticket moves to the next skilled agent (busy), never to them.
        await admin.PutAsJsonAsync($"/api/support/team/{free.Id}", new
        {
            skills = new[] { "messaging" }, team = "Support", onLeaveUntilUtc = DateTime.UtcNow.AddDays(2),
        });
        t = await Ticket(f, sms);
        Assert.Equal(busy.Id, t.AssigneeId);
        var leave = await f.WithDb(db => db.Set<AssignmentDecision>().AsNoTracking()
            .SingleAsync(d => d.TicketId == sms && d.Kind == AssignmentKinds.Leave));
        Assert.Contains("on leave", leave.Reason);

        // Nobody left with the skill: it falls back to the Unassigned queue.
        await admin.PutAsJsonAsync($"/api/support/team/{busy.Id}", new
        {
            skills = new[] { "messaging" }, team = "Support", onLeaveUntilUtc = DateTime.UtcNow.AddDays(2),
        });
        Assert.Null((await Ticket(f, sms)).AssigneeId);
        Assert.Equal(TicketStatuses.New, (await Ticket(f, sms)).Status);
        Assert.NotEqual(unskilled.Id, (await Ticket(f, sms)).AssigneeId);
    }

    [Fact]
    public async Task Escalation_goes_to_the_team_lead_and_a_duplicate_is_closed_for_kavanii()
    {
        using var f = new BackOfficeFactory();
        var admin = await f.SignedInClient(StaffRole.Admin);
        var lead = await f.SeedStaff(StaffRole.Support);
        await admin.PutAsJsonAsync($"/api/support/team/{lead.Id}", new { team = "Support", isTeamLead = true });
        var (practice, customer, id, number) = await RaiseAsync(f);
        var (_, _, second, _) = await RaiseAsync(f);

        var escalated = await Json(await admin.PostAsJsonAsync($"/api/support/tickets/{id}/escalate", new { note = "Needs a lead" }));
        Assert.Equal("escalated", escalated.GetProperty("status").GetString());
        Assert.Equal(lead.Id.ToString(), escalated.GetProperty("assigneeId").GetString());
        Assert.True(await f.WithDb(db => db.Set<AssignmentDecision>().AnyAsync(d => d.TicketId == id && d.Kind == AssignmentKinds.Escalation)));

        var dup = await Json(await admin.PostAsJsonAsync($"/api/support/tickets/{second}/duplicate", new { of = number }));
        Assert.Equal("duplicate", dup.GetProperty("status").GetString());
        Assert.Equal(number, dup.GetProperty("duplicateOf").GetProperty("number").GetString());
        Assert.Equal("closed", dup.GetProperty("kavaniiStatus").GetString());
        var original = await Json(await admin.GetAsync($"/api/support/tickets/{id}"));
        Assert.Single(original.GetProperty("links").EnumerateArray());

        var work = await Json(await admin.PostAsJsonAsync($"/api/support/tickets/{id}/work-items",
            new { @ref = "dev-1182", title = "Print fix", url = "https://dev.example.test/DEV-1182", status = "In progress", release = "2026.12" }));
        Assert.Equal("DEV-1182", work.GetProperty("workItems")[0].GetProperty("ref").GetString());
        var audit = await f.WithDb(db => db.AuditEvents.AsNoTracking().Where(a => a.Target!.Contains(id.ToString())).Select(a => a.Action).ToListAsync());
        Assert.Contains(SupportAuditActions.Escalate, audit);
        Assert.Contains(SupportAuditActions.WorkItem, audit);
        _ = practice;
        _ = customer;
    }

    // ---------- Triage ----------

    [Fact]
    public void The_keyword_triage_is_deterministic()
    {
        var categories = new List<SupportCategory>
        {
            new() { Key = "messaging", Name = "Messaging", Order = 1, Keywords = "sms,reminder,reminders" },
            new() { Key = "billing", Name = "Billing", Order = 2, Keywords = "invoice,payment" },
            new() { Key = "other", Name = "Other", Order = 99 },
        };
        var triage = new KeywordTicketTriage();
        var s = triage.Suggest("SMS reminders not sending", "None of our reminders went out today.", null, categories);
        Assert.Equal("messaging", s.Category);
        Assert.Equal(TicketSeverities.S2, s.Severity);
        Assert.Equal(TicketPriorities.High, s.Priority);
        Assert.InRange(s.Confidence, 0.5, 0.95);
        Assert.Equal(s, triage.Suggest("SMS reminders not sending", "None of our reminders went out today.", null, categories) with { Reasons = s.Reasons });
        Assert.Equal(TicketSeverities.S1, triage.Suggest("Outage", "Everyone is locked out", null, categories).Severity);
        Assert.Equal(TicketSeverities.S4, triage.Suggest("How do I add a payment type?", null, null, categories).Severity);
        Assert.Equal("other", triage.Suggest("Hello", null, null, categories).Category);
    }
}
