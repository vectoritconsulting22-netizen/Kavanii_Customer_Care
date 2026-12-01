using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The agent console: who can do what, replies and notes, assignment, status, linking, and the audit log.</summary>
public sealed class SupportStaffTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private async Task<(Guid Practice, Guid Person, Guid TicketId)> RaiseAsync()
    {
        var practice = Guid.NewGuid();
        var person = Guid.NewGuid();
        var client = await factory.SupportServiceClient(person);
        var id = (await Json(await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets",
            SupportServiceApiTests.NewTicket()))).GetProperty("id").GetGuid();
        return (practice, person, id);
    }

    [Fact]
    public async Task Billing_can_look_but_not_act_and_nobody_signed_out_gets_in()
    {
        var (_, _, id) = await RaiseAsync();
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.OK, (await billing.GetAsync("/api/support/tickets")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await billing.GetAsync($"/api/support/tickets/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await billing.PostAsJsonAsync($"/api/support/tickets/{id}/replies", new { text = "Hello" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await billing.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "solved" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await billing.PostAsJsonAsync("/api/support/presence", new { status = "available" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await billing.PostAsync("/api/support/import/zoho?dryRun=true", new StringContent("a,b", Encoding.UTF8, "text/csv"))).StatusCode);

        // Support can't import (Admin only).
        var support = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await support.PostAsync("/api/support/import/zoho?dryRun=true", new StringContent("a,b", Encoding.UTF8, "text/csv"))).StatusCode);

        var anonymous = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/support/tickets")).StatusCode);

        // Without the anti-forgery header a change is refused before anything else.
        var noHeader = await factory.SignedInClient(StaffRole.Support);
        noHeader.DefaultRequestHeaders.Remove("X-Requested-With");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await noHeader.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "solved" })).StatusCode);
    }

    [Fact]
    public async Task A_public_reply_queues_an_email_and_a_kavanii_event_and_a_note_queues_nothing()
    {
        var (practice, person, id) = await RaiseAsync();
        var agent = await factory.SignedInClient(StaffRole.Support);

        var note = await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies", new { text = "Checking the logs", @internal = true });
        Assert.Equal(HttpStatusCode.OK, note.StatusCode);
        Assert.Equal(0, await factory.WithDb(db => db.SupportOutbox.CountAsync(o => o.TicketId == id)));

        var reply = await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies",
            new { text = "Please try again now.", status = "pending" });
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        var detail = await Json(reply);
        Assert.Equal("pending-customer", detail.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("assigneeId").ValueKind);

        var queued = await factory.WithDb(db => db.SupportOutbox.AsNoTracking().Where(o => o.TicketId == id).ToListAsync());
        var ev = Assert.Single(queued, o => o.Kind == OutboxKinds.TicketEvent);
        Assert.Equal(practice, ev.PracticeId);
        var payload = JsonDocument.Parse(ev.PayloadJson).RootElement;
        Assert.Equal("ticket.replied", payload.GetProperty("type").GetString());
        Assert.Equal(person.ToString(), payload.GetProperty("userId").GetString());
        Assert.Equal("pending", payload.GetProperty("status").GetString());
        Assert.Equal("Please try again now.", payload.GetProperty("message").GetProperty("text").GetString());

        var mail = Assert.Single(queued, o => o.Kind == OutboxKinds.Email);
        var email = JsonSerializer.Deserialize<OutboundEmail>(mail.PayloadJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("ada@example.test", email.To);
        Assert.StartsWith("[KAV-", email.Subject);
        Assert.Contains("Please try again now.", email.Text);
        Assert.Contains("patient", email.Text);

        // The audit log has both, without the words written.
        var audit = await factory.WithDb(db => db.AuditEvents.AsNoTracking()
            .Where(a => a.Action.StartsWith("support.")).ToListAsync());
        Assert.Contains(audit, a => a.Action == SupportAuditActions.Note);
        Assert.Contains(audit, a => a.Action == SupportAuditActions.Reply && a.Detail!.Contains("Emailed"));
        Assert.DoesNotContain(audit, a => (a.Detail ?? "").Contains("Please try again now."));
    }

    [Fact]
    public async Task Assign_status_and_practice_links_are_checked_and_audited()
    {
        var (_, _, id) = await RaiseAsync();
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var billingStaff = await factory.SeedStaff(StaffRole.Billing);
        var supportStaff = await factory.SeedStaff(StaffRole.Support);

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync($"/api/support/tickets/{id}/assign", new { staffId = billingStaff.Id })).StatusCode);
        var assigned = await Json(await admin.PostAsJsonAsync($"/api/support/tickets/{id}/assign", new { staffId = supportStaff.Id }));
        Assert.Equal(supportStaff.Id.ToString(), assigned.GetProperty("assigneeId").GetString());

        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "done" })).StatusCode);
        var solved = await Json(await admin.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "solved" }));
        Assert.Equal("resolved", solved.GetProperty("status").GetString());
        Assert.Equal(1, await factory.WithDb(db => db.SupportOutbox.CountAsync(o => o.TicketId == id &&
            o.Kind == OutboxKinds.TicketEvent && o.PayloadJson.Contains("ticket.status"))));

        // A ticket raised in Kavanii can't be moved to another practice.
        var moved = await admin.PostAsJsonAsync($"/api/support/tickets/{id}/practice", new { practiceId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Conflict, moved.StatusCode);

        var audit = await factory.WithDb(db => db.AuditEvents.AsNoTracking().Where(a => a.Target!.Contains(id.ToString())).ToListAsync());
        Assert.Contains(audit, a => a.Action == SupportAuditActions.Assign);
        Assert.Contains(audit, a => a.Action == SupportAuditActions.Status && a.Detail!.Contains("Resolved"));
    }

    [Fact]
    public async Task The_live_hub_takes_only_signed_in_staff()
    {
        var anonymous = factory.Client();
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.PostAsync("/hubs/support/negotiate?negotiateVersion=1", null)).StatusCode);
        // A service token isn't a staff session.
        var service = await factory.SupportServiceClient(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await service.PostAsync("/hubs/support/negotiate?negotiateVersion=1", null)).StatusCode);
        var billing = await factory.SignedInClient(StaffRole.Billing);
        Assert.Equal(HttpStatusCode.OK, (await billing.PostAsync("/hubs/support/negotiate?negotiateVersion=1", null)).StatusCode);
    }

    [Fact]
    public async Task Presence_marks_an_agent_available_and_away_and_is_audited()
    {
        var agent = await factory.SignedInClient(StaffRole.Support);
        var available = await Json(await agent.PostAsJsonAsync("/api/support/presence", new { status = "available" }));
        Assert.Equal("available", available.GetProperty("status").GetString());
        Assert.True(available.GetProperty("online").GetBoolean());
        Assert.True(available.GetProperty("availability").GetProperty("available").GetBoolean());

        var away = await Json(await agent.PostAsJsonAsync("/api/support/presence", new { status = "away" }));
        Assert.False(away.GetProperty("online").GetBoolean());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await agent.PostAsJsonAsync("/api/support/presence", new { status = "busy" })).StatusCode);
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(a => a.Action == SupportAuditActions.Presence)));
    }

    [Fact]
    public async Task An_email_ticket_can_be_linked_to_a_known_practice()
    {
        var account = await factory.SeedAccount();
        var client = factory.Client(withHeader: false);
        var result = await EmailInboundTests.Send(client, new { from = "new.person@clinic.test", fromName = "New Person",
            subject = "Hello", text = "How do I sign up?", messageId = $"<{Guid.NewGuid()}@mail.test>" });
        var id = (await Json(result)).GetProperty("ticketId").GetString();

        var admin = await factory.SignedInClient(StaffRole.Support);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsJsonAsync($"/api/support/tickets/{id}/practice", new { practiceId = Guid.NewGuid() })).StatusCode);
        var linked = await Json(await admin.PostAsJsonAsync($"/api/support/tickets/{id}/practice", new { practiceId = account.PracticeId }));
        Assert.Equal(account.PracticeName, linked.GetProperty("practiceName").GetString());

        var search = await Json(await admin.GetAsync($"/api/support/tickets?practiceId={account.PracticeId}&status=all"));
        Assert.Equal(1, search.GetProperty("total").GetInt32());
    }
}

/// <summary>Contract 6.5: email in, threading and duplicates.</summary>
public sealed class EmailInboundTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    internal static Task<HttpResponseMessage> Send(HttpClient client, object body, string key = BackOfficeFactory.EmailInboundKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/email") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Email-Key", key);
        return client.SendAsync(request);
    }

    private static string MessageId() => $"<{Guid.NewGuid():N}@mail.example.test>";

    [Fact]
    public async Task A_wrong_key_is_refused()
    {
        var client = factory.Client(withHeader: false);
        var response = await Send(client, new { from = "a@b.test", subject = "x", text = "y" }, key: "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_unknown_sender_gets_a_ticket_and_replies_thread_by_number_or_in_reply_to()
    {
        var client = factory.Client(withHeader: false);
        var first = await Json(await Send(client, new
        {
            from = "Someone@Unknown.test", fromName = "Some One", subject = "Fwd: Login trouble",
            text = "I can't sign in.", messageId = MessageId(),
        }));
        Assert.False(first.GetProperty("threaded").GetBoolean());
        var ticketId = first.GetProperty("ticketId").GetGuid();
        var number = first.GetProperty("number").GetString();
        var ticket = await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.Id == ticketId));
        Assert.Equal("email", ticket.Source);
        Assert.Null(ticket.PracticeId);
        Assert.Equal("someone@unknown.test", ticket.RequesterEmail);
        Assert.Equal("Login trouble", ticket.Subject);

        // By the number in the subject.
        var byNumber = await Json(await Send(client, new
        {
            from = "someone@unknown.test", subject = $"Re: [{number}] Login trouble", text = "Still stuck.", messageId = MessageId(),
        }));
        Assert.True(byNumber.GetProperty("threaded").GetBoolean());
        Assert.Equal(ticketId, byNumber.GetProperty("ticketId").GetGuid());

        // An agent replies; the customer's mail client answers that email without the number in the subject.
        var agent = await factory.SignedInClient(StaffRole.Support);
        await agent.PostAsJsonAsync($"/api/support/tickets/{ticketId}/replies", new { text = "Reset your password from the sign-in page." });
        var sentId = await factory.WithDb(db => db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == ticketId && m.From == MessageFrom.Support).Select(m => m.EmailMessageId).SingleAsync());
        Assert.NotNull(sentId);
        var byReplyTo = await Json(await Send(client, new
        {
            from = "someone@unknown.test", subject = "Re: Login trouble", text = "That worked, thanks.",
            messageId = MessageId(), inReplyTo = sentId,
        }));
        Assert.True(byReplyTo.GetProperty("threaded").GetBoolean());
        Assert.Equal(ticketId, byReplyTo.GetProperty("ticketId").GetGuid());
        Assert.Equal(4, await factory.WithDb(db => db.SupportMessages.CountAsync(m => m.TicketId == ticketId)));
    }

    [Fact]
    public async Task The_same_message_twice_is_a_duplicate_and_bad_attachments_are_left_out()
    {
        var client = factory.Client(withHeader: false);
        var id = MessageId();
        var body = new
        {
            from = "files@clinic.test", subject = "Screens", html = "<p>See <b>attached</b></p>", messageId = id,
            attachments = new object[]
            {
                new { fileName = "a.png", contentType = "image/png", contentBase64 = SupportServiceApiTests.PngBase64 },
                new { fileName = "virus.exe", contentType = "image/png", contentBase64 = SupportText.Base64("MZ not a png") },
            },
        };
        var first = await Json(await Send(client, body));
        var second = await Json(await Send(client, body));
        Assert.False(first.GetProperty("duplicate").GetBoolean());
        Assert.True(second.GetProperty("duplicate").GetBoolean());
        var ticketId = first.GetProperty("ticketId").GetGuid();
        Assert.Equal(ticketId, second.GetProperty("ticketId").GetGuid());

        var messages = await factory.WithDb(db => db.SupportMessages.AsNoTracking().Where(m => m.TicketId == ticketId)
            .OrderBy(m => m.Id).ToListAsync());
        Assert.Equal("See attached", messages[0].Text);
        Assert.Contains(messages, m => m.Visibility == MessageVisibility.Internal && m.Text.Contains("1 attachment wasn't kept"));
        Assert.Equal(1, await factory.WithDb(db => db.SupportAttachments.CountAsync(a => a.TicketId == ticketId)));
    }

    [Fact]
    public async Task A_reply_to_a_closed_ticket_starts_a_new_one_that_mentions_it()
    {
        var client = factory.Client(withHeader: false);
        var first = await Json(await Send(client, new { from = "late@clinic.test", subject = "Old issue", text = "Help", messageId = MessageId() }));
        var ticketId = first.GetProperty("ticketId").GetGuid();
        var number = first.GetProperty("number").GetString();
        await factory.WithDb(async db =>
        {
            (await db.SupportTickets.SingleAsync(t => t.Id == ticketId)).Status = TicketStatuses.Closed;
            return await db.SaveChangesAsync();
        });
        var next = await Json(await Send(client, new { from = "late@clinic.test", subject = $"Re: [{number}] Old issue", text = "It's back", messageId = MessageId() }));
        Assert.False(next.GetProperty("threaded").GetBoolean());
        Assert.NotEqual(ticketId, next.GetProperty("ticketId").GetGuid());
        var text = await factory.WithDb(db => db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == next.GetProperty("ticketId").GetGuid()).Select(m => m.Text).FirstAsync());
        Assert.Contains(number!, text);
    }
}

/// <summary>Zoho Desk CSV import: dry run, import, idempotent re-upload, and refusals.</summary>
public sealed class ZohoImportTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private const string Export =
        "Ticket Id,Ticket Number,Subject,Description,Status,Email,Contact Name,Account Name,Created Time,Closed Time,Priority,Practice Ref,Department\r\n" +
        "9001,101,\"Invoice, printing\",\"<p>Line one</p><p>Line \"\"two\"\"</p>\",Open,ada@clinic.test,Ada Lovelace,City Physio,28 Nov 2026 10:15 AM,,High,,Support\r\n" +
        "9002,102,Closed one,\"Multi\nline\",Closed,grace@clinic.test,Grace Hopper,Harbour Chiro,01 Nov 2026 09:00 AM,02 Nov 2026 03:30 PM,Low,{PRACTICE},Support\r\n" +
        "9003,103,Waiting,Waiting on them,On Hold,,,,not a date,,Medium,,Support\r\n" +
        "9004,,No number,Text,Open,,,,,,,,Support\r\n" +
        "9005,101,Duplicate of 101,Text,Open,,,,,,,,Support\r\n";

    private async Task<HttpResponseMessage> Upload(HttpClient admin, string csv, bool dryRun) =>
        await admin.PostAsync($"/api/support/import/zoho?dryRun={dryRun.ToString().ToLowerInvariant()}",
            new StringContent(csv, Encoding.UTF8, "text/csv"));

    [Fact]
    public async Task A_dry_run_saves_nothing_then_the_import_runs_once()
    {
        var account = await factory.SeedAccount();
        var csv = Export.Replace("{PRACTICE}", account.PracticeId.ToString());
        var admin = await factory.SignedInClient(StaffRole.Admin);

        var dry = await Json(await Upload(admin, csv, dryRun: true));
        Assert.True(dry.GetProperty("dryRun").GetBoolean());
        Assert.Equal(5, dry.GetProperty("rows").GetInt32());
        Assert.Equal(2, dry.GetProperty("toImport").GetInt32());
        Assert.Equal(0, dry.GetProperty("alreadyImported").GetInt32());
        var skipped = dry.GetProperty("skipped").EnumerateArray().Select(s => s.GetProperty("reason").GetString()).ToList();
        Assert.Equal(3, skipped.Count);
        Assert.Contains(skipped, r => r!.Contains("isn't a date"));
        Assert.Contains(skipped, r => r!.Contains("No ticket number"));
        Assert.Contains(skipped, r => r!.Contains("twice"));
        Assert.Equal("Ticket Number", dry.GetProperty("columns").GetProperty("number").GetString());
        Assert.Contains("Department", dry.GetProperty("ignoredColumns").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(0, await factory.WithDb(db => db.SupportTickets.CountAsync(t => t.Source == TicketSources.ZohoImport)));

        var run = await Json(await Upload(admin, csv, dryRun: false));
        Assert.False(run.GetProperty("dryRun").GetBoolean());
        Assert.Equal(2, run.GetProperty("toImport").GetInt32());
        var imported = await factory.WithDb(db => db.SupportTickets.AsNoTracking()
            .Where(t => t.Source == TicketSources.ZohoImport).OrderBy(t => t.ExternalRef).ToListAsync());
        Assert.Equal(["zoho:101", "zoho:102"], imported.Select(t => t.ExternalRef));
        Assert.Equal("Invoice, printing", imported[0].Subject);
        Assert.Equal(TicketStatuses.New, imported[0].Status);
        Assert.Equal("high", imported[0].Impact);
        // 10:15 am Sydney daylight time is 23:15 UTC the day before.
        Assert.Equal(new DateTime(2026, 11, 27, 23, 15, 0, DateTimeKind.Utc), imported[0].CreatedUtc);
        Assert.Equal(TicketStatuses.Closed, imported[1].Status);
        Assert.Equal(account.PracticeId, imported[1].PracticeId);
        Assert.Equal(account.PracticeName, imported[1].PracticeName);
        var firstText = await factory.WithDb(db => db.SupportMessages.AsNoTracking()
            .Where(m => m.TicketId == imported[0].Id && m.From == MessageFrom.Customer).Select(m => m.Text).SingleAsync());
        Assert.Equal("Line one\nLine \"two\"", firstText);
        // Nothing is sent to anyone for imported tickets.
        Assert.Equal(0, await factory.WithDb(db => db.SupportOutbox.CountAsync(o => imported.Select(t => t.Id).Contains(o.TicketId!.Value))));

        // The same file again creates nothing new.
        var again = await Json(await Upload(admin, csv, dryRun: false));
        Assert.Equal(0, again.GetProperty("toImport").GetInt32());
        Assert.Equal(2, again.GetProperty("alreadyImported").GetInt32());
        Assert.Equal(2, await factory.WithDb(db => db.SupportTickets.CountAsync(t => t.Source == TicketSources.ZohoImport)));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(a => a.Action == SupportAuditActions.Import)));
        Assert.True(await factory.WithDb(db => db.AuditEvents.AnyAsync(a => a.Action == SupportAuditActions.ImportDryRun)));
    }

    [Fact]
    public async Task A_file_that_isnt_a_zoho_export_is_refused()
    {
        var admin = await factory.SignedInClient(StaffRole.Admin);
        var response = await Upload(admin, "Name,Phone\r\nAda,0400\r\n", dryRun: true);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("Ticket Number", await response.Content.ReadAsStringAsync());
        var cut = await Upload(admin, "Ticket Number,Subject\r\n1,\"never closed", dryRun: true);
        Assert.Equal(HttpStatusCode.BadRequest, cut.StatusCode);
    }

    [Fact]
    public void Csv_handles_quotes_commas_and_line_breaks()
    {
        var rows = Csv.Parse("a,b,c\r\n\"x, y\",\"line\nbreak\",\"say \"\"hi\"\"\"\r\n");
        Assert.Equal(2, rows.Count);
        Assert.Equal(["x, y", "line\nbreak", "say \"hi\""], rows[1]);
    }
}

/// <summary>The support outbox: ticket events to Kavanii and emails, with retries.</summary>
public sealed class SupportOutboxTests
{
    private static BackOfficeFactory Factory(StubKavanii kavanii)
    {
        var factory = new BackOfficeFactory { KavaniiHandler = kavanii };
        factory.Settings["Kavanii:BaseUrl"] = "https://kavanii.test/";
        factory.Settings["Kavanii:ClientId"] = "backoffice";
        factory.Settings["Kavanii:ClientSecret"] = "test-only-backoffice-secret";
        return factory;
    }

    private static async Task<SupportOutboxResult> SendDue(BackOfficeFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<SupportOutboxSender>().SendDueAsync(CancellationToken.None);
    }

    private static Task MakeDue(BackOfficeFactory factory) => factory.WithDb(async db =>
    {
        foreach (var row in db.SupportOutbox.Where(o => o.SentUtc == null)) row.NextAttemptUtc = DateTime.UtcNow.AddSeconds(-1);
        return await db.SaveChangesAsync();
    });

    [Fact]
    public async Task A_ticket_event_is_retried_until_kavanii_takes_it_and_the_email_goes_once()
    {
        var kavanii = new StubKavanii();
        kavanii.EventResults.Enqueue(HttpStatusCode.ServiceUnavailable);
        using var factory = Factory(kavanii);
        var practice = Guid.NewGuid();
        var person = Guid.NewGuid();
        var client = await factory.SupportServiceClient(person);
        var id = (await (await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", SupportServiceApiTests.NewTicket()))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var agent = await factory.SignedInClient(StaffRole.Support);
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/replies", new { text = "We've fixed it." });

        // Try 1: the email goes; Kavanii is down, so the event waits 5 seconds.
        Assert.Equal(new SupportOutboxResult(1, 1, 0), await SendDue(factory));
        Assert.Contains(factory.Emails.Sent, e => e.Text.Contains("We've fixed it.") && e.To == "ada@example.test");
        var row = await factory.WithDb(db => db.SupportOutbox.AsNoTracking().SingleAsync(o => o.Kind == OutboxKinds.TicketEvent && o.TicketId == id));
        Assert.Equal(1, row.Attempts);
        Assert.NotNull(row.LastError);
        Assert.InRange((row.NextAttemptUtc - row.LastAttemptUtc!.Value).TotalSeconds, 4, 6);
        Assert.Equal(new SupportOutboxResult(0, 0, 0), await SendDue(factory));

        // Try 2 works; nothing goes twice.
        await MakeDue(factory);
        Assert.Equal(new SupportOutboxResult(1, 0, 0), await SendDue(factory));
        Assert.Equal(2, kavanii.TicketEvents.Count);
        var (path, body) = kavanii.TicketEvents.Last();
        Assert.Equal($"/service/v1/practices/{practice}/ticket-events", path);
        Assert.Equal("ticket.replied", body.GetProperty("type").GetString());
        Assert.Equal(person.ToString(), body.GetProperty("userId").GetString());
        Assert.Equal(row.EventId.ToString(), body.GetProperty("eventId").GetString());
        await MakeDue(factory);
        Assert.Equal(new SupportOutboxResult(0, 0, 0), await SendDue(factory));
        Assert.Single(factory.Emails.Sent, e => e.Text.Contains("We've fixed it."));
    }

    [Fact]
    public async Task A_refusal_from_kavanii_is_final()
    {
        var kavanii = new StubKavanii();
        kavanii.EventResults.Enqueue(HttpStatusCode.NotFound);
        using var factory = Factory(kavanii);
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var id = (await (await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", SupportServiceApiTests.NewTicket()))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var agent = await factory.SignedInClient(StaffRole.Support);
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "solved" });

        Assert.Equal(new SupportOutboxResult(0, 0, 1), await SendDue(factory));
        var row = await factory.WithDb(db => db.SupportOutbox.AsNoTracking().SingleAsync(o => o.TicketId == id));
        Assert.NotNull(row.GaveUpUtc);
        await MakeDue(factory);
        Assert.Equal(new SupportOutboxResult(0, 0, 0), await SendDue(factory));
        Assert.Single(kavanii.TicketEvents);
    }

    [Fact]
    public async Task Without_a_kavanii_connection_events_wait_untried()
    {
        using var factory = new BackOfficeFactory();
        var practice = Guid.NewGuid();
        var client = await factory.SupportServiceClient(Guid.NewGuid());
        var id = (await (await client.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets", SupportServiceApiTests.NewTicket()))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var agent = await factory.SignedInClient(StaffRole.Support);
        await agent.PostAsJsonAsync($"/api/support/tickets/{id}/status", new { status = "pending" });

        Assert.Equal(new SupportOutboxResult(0, 0, 0), await SendDue(factory));
        var row = await factory.WithDb(db => db.SupportOutbox.AsNoTracking().SingleAsync(o => o.TicketId == id));
        Assert.Equal(0, row.Attempts);
    }
}

public sealed class SupportHoursTests
{
    [Fact]
    public void The_default_hours_are_weekdays_in_sydney()
    {
        var hours = SupportHours.Parse(SupportHours.Default);
        // Tuesday 1 Dec 2026, 9:00 am Sydney (AEDT, UTC+11) = Monday 30 Nov 22:00 UTC.
        Assert.True(hours.IsOpen(new DateTime(2026, 11, 30, 22, 0, 0, DateTimeKind.Utc)));
        // Tuesday 7:30 am Sydney is closed; it opens at 8.
        var early = new DateTime(2026, 11, 30, 20, 30, 0, DateTimeKind.Utc);
        Assert.False(hours.IsOpen(early));
        Assert.Equal(new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc), hours.NextOpenUtc(early));
        // Saturday noon Sydney is closed; next open is Monday 8 am.
        var saturday = new DateTime(2026, 12, 5, 1, 0, 0, DateTimeKind.Utc);
        Assert.False(hours.IsOpen(saturday));
        Assert.Equal(new DateTime(2026, 12, 6, 21, 0, 0, DateTimeKind.Utc), hours.NextOpenUtc(saturday));
        Assert.Equal("Monday to Friday, 8 am to 6 pm (Sydney time)", hours.Describe());
    }

    [Theory]
    [InlineData("Mon,Wed,Fri 09:30-17:00 Australia/Perth", true)]
    [InlineData("Mon-Sun 00:00-24:00 UTC", true)]
    [InlineData("Mon-Fri 18:00-08:00 Australia/Sydney", false)]
    [InlineData("Weekdays 9-5", false)]
    [InlineData("Mon-Fri 08:00-18:00 Mars/Olympus", false)]
    public void Hours_are_read_or_refused(string text, bool valid)
    {
        Assert.Equal(valid, SupportHours.TryParse(text, out _));
    }
}
