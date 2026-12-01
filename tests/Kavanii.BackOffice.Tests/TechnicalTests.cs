using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Kavanii.BackOffice.Api.Support;
using Kavanii.BackOffice.Api.Technical;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

/// <summary>Technical workspace: sanitised tickets, no customer records, views, the technical record and resolving.</summary>
public sealed class TechnicalTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static Task<JsonElement> Json(HttpResponseMessage r) => SupportServiceApiTests.Json(r);

    private async Task<(Guid Practice, HttpClient Customer, Guid TicketId)> RaiseAsync(string subject = "SMS reminders not sending")
    {
        var practice = Guid.NewGuid();
        var customer = await factory.SupportServiceClient(Guid.NewGuid());
        var created = await Json(await customer.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets",
            SupportServiceApiTests.NewTicket(subject)));
        return (practice, customer, created.GetProperty("id").GetGuid());
    }

    private static async Task<(HttpClient Client, Guid Id)> SignInAsync(BackOfficeFactory f, StaffRole role)
    {
        var staff = await f.SeedStaff(role);
        var client = f.Client();
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email = staff.Email, password = staff.Password });
        step.EnsureSuccessStatusCode();
        var token = (await step.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(staff.Secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return (client, staff.Id);
    }

    // ---------- Sanitiser ----------

    [Theory]
    [InlineData("Email me at jane.doe@clinic.com.au please", "jane.doe", Sanitiser.Email)]
    [InlineData("Call 0412 345 678 after 3", "0412", Sanitiser.Phone)]
    [InlineData("Office (02) 9876 5432", "9876", Sanitiser.Phone)]
    [InlineData("Mobile +61 412 345 678", "412 345", Sanitiser.Phone)]
    [InlineData("Ring 1300 123 456", "123 456", Sanitiser.Phone)]
    [InlineData("Medicare 2123 45670 1 was rejected", "45670", Sanitiser.Medicare)]
    [InlineData("Medicare 2123456701/1 was rejected", "2123456701", Sanitiser.Medicare)]
    [InlineData("Patient John Smith can't book", "John", Sanitiser.Name)]
    [InlineData("pt: Mrs Jones missed her reminder", "Jones", Sanitiser.Name)]
    [InlineData("Pt. Anna Lee", "Anna", Sanitiser.Name)]
    [InlineData("patient name: mary lee", "mary", Sanitiser.Name)]
    [InlineData("the patient called Bob Brown rang", "Bob", Sanitiser.Name)]
    public void Sanitiser_strips_personal_details(string text, string gone, string marker)
    {
        var clean = Sanitiser.Clean(text);
        Assert.DoesNotContain(gone, clean);
        Assert.Contains(marker, clean);
    }

    [Theory]
    [InlineData("The Patient Details screen crashes on v2026.11 since 2026-12-01")]
    [InlineData("See KAV-2026-000231 and DEV-1182, build 20261201")]
    [InlineData("the patient was unable to log in")]
    public void Sanitiser_leaves_technical_text_alone(string text) => Assert.Equal(text, Sanitiser.Clean(text));

    // ---------- No customer records ----------

    [Fact]
    public async Task Technical_sees_no_requester_or_practice_details()
    {
        var (practice, customer, id) = await RaiseAsync();
        var org = Random.Shared.Next(200_000, 900_000);
        await factory.SeedAccount(a => { a.PracticeId = practice; a.PracticeName = "City Physio"; a.OrgNumber = org; });
        (await customer.PostAsJsonAsync($"/api/v1/practices/{practice}/tickets/{id}/replies",
            new { text = "Call me on 0412 345 678 or ada@example.test. Patient John Smith got no SMS. Medicare 2123 45670 1." }))
            .EnsureSuccessStatusCode();

        var (tech, _) = await SignInAsync(factory, StaffRole.Technical);
        var response = await tech.GetAsync($"/api/technical/tickets/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        foreach (var secret in new[] { "Ada", "Lovelace", "ada@example.test", "City Physio", "0412 345 678", "John Smith",
                     "2123 45670", practice.ToString() })
            Assert.DoesNotContain(secret, raw, StringComparison.OrdinalIgnoreCase);
        var detail = JsonDocument.Parse(raw).RootElement;
        Assert.Equal($"ORG-{org:D6}", detail.GetProperty("orgNumber").GetString());
        Assert.Equal("Billing", detail.GetProperty("diagnostics").GetProperty("module").GetString());
        Assert.Equal("2026.11", detail.GetProperty("diagnostics").GetProperty("appVersion").GetString());
        var messages = detail.GetProperty("messages").EnumerateArray().ToList();
        Assert.All(messages.Where(m => m.GetProperty("from").GetString() == "customer"),
            m => Assert.Equal("Customer", m.GetProperty("author").GetString()));
        Assert.Contains(messages, m => m.GetProperty("text").GetString()!.Contains(Sanitiser.Phone));

        var list = await tech.GetStringAsync("/api/technical/tickets?view=unassigned");
        Assert.DoesNotContain("City Physio", list);
        Assert.DoesNotContain("ada@example.test", list);

        // Customer records and the support desk itself stay closed to Technical staff.
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync($"/api/support/tickets/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await tech.GetAsync("/api/customers")).StatusCode);

        var audit = await factory.WithDb(db => db.AuditEvents.AsNoTracking().Where(a => a.Action == TechnicalAuditActions.View)
            .Select(a => a.Detail).ToListAsync());
        Assert.NotEmpty(audit);
    }

    [Fact]
    public async Task Billing_and_sales_get_403()
    {
        var (_, _, id) = await RaiseAsync();
        foreach (var role in new[] { StaffRole.Billing, StaffRole.Sales })
        {
            var (client, _) = await SignInAsync(factory, role);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/technical/views")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/technical/tickets/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"/api/technical/tickets/{id}/record",
                new { rootCause = "x" })).StatusCode);
        }
        foreach (var role in new[] { StaffRole.Support, StaffRole.Admin, StaffRole.PlatformOwner })
        {
            var (client, _) = await SignInAsync(factory, role);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/technical/views")).StatusCode);
        }
    }

    // ---------- Views ----------

    [Fact]
    public async Task Views_count_the_right_tickets()
    {
        using var f = new BackOfficeFactory();
        var (tech, me) = await SignInAsync(f, StaffRole.Technical);
        var support = await f.SeedStaff(StaffRole.Support);
        var now = DateTime.UtcNow;
        var n = 0;
        SupportTicket T(string status, Action<SupportTicket>? change = null)
        {
            n++;
            var t = new SupportTicket
            {
                Number = 50_000 + n, Reference = $"KAV-TEST-{n:000}", Subject = $"Ticket {n}", Status = status,
                CreatedUtc = now.AddDays(-40), UpdatedUtc = now,
            };
            change?.Invoke(t);
            return t;
        }

        var e = T(TicketStatuses.Resolved, t => t.ResolvedUtc = now.AddDays(-2));
        await f.WithDb(async db =>
        {
            db.SupportTickets.AddRange(
                T(TicketStatuses.InProgress, t => { t.AssigneeId = me; t.Severity = TicketSeverities.S1; t.SlaResolveDueUtc = now.AddHours(-1); }),
                T(TicketStatuses.New, t => t.Tags = "login,investigate"),
                T(TicketStatuses.PendingTechnical, t => { t.Severity = TicketSeverities.S2; t.Classification = "problem"; }),
                T(TicketStatuses.PendingCustomer, t => { t.AssigneeId = support.Id; t.Classification = "feature"; t.SlaPausedUtc = now; }),
                e,
                T(TicketStatuses.Closed, t => { t.ResolvedUtc = now.AddDays(-30); t.ClosedUtc = now.AddDays(-30); }),
                T(TicketStatuses.Closed, t => { t.AssigneeId = me; t.ResolvedUtc = now.AddDays(-1); t.ClosedUtc = now.AddDays(-1); t.Severity = TicketSeverities.S1; }));
            db.Set<TicketWorkItem>().Add(new TicketWorkItem
            {
                TicketId = e.Id, Ref = "DEV-1182", Release = "2026.12", CreatedUtc = now, UpdatedUtc = now,
            });
            return await db.SaveChangesAsync();
        });

        var views = (await Json(await tech.GetAsync("/api/technical/views"))).GetProperty("items").EnumerateArray()
            .ToDictionary(v => v.GetProperty("key").GetString()!, v => v.GetProperty("count").GetInt32());
        Assert.Equal(1, views["mine"]);
        Assert.Equal(2, views["unassigned"]);
        Assert.Equal(1, views["critical"]);
        Assert.Equal(1, views["overdue"]);
        Assert.Equal(2, views["investigate"]);
        Assert.Equal(1, views["pending-customer"]);
        Assert.Equal(2, views["defects"]);
        Assert.Equal(1, views["features"]);
        Assert.Equal(1, views["release"]);
        Assert.Equal(2, views["recent"]); // resolved 2 days ago, and the ticket closed yesterday

        var critical = await Json(await tech.GetAsync("/api/technical/tickets?view=critical"));
        Assert.Equal("Ticket 2", Assert.Single(critical.GetProperty("items").EnumerateArray()).GetProperty("subject").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await tech.GetAsync("/api/technical/tickets?view=everything")).StatusCode);
    }

    // ---------- Record, resolving ----------

    [Fact]
    public async Task Resolving_needs_the_root_cause_and_permanent_fix()
    {
        var (_, _, id) = await RaiseAsync();
        var (tech, _) = await SignInAsync(factory, StaffRole.Technical);

        var refused = await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/resolve", new { });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var saved = await Json(await tech.PutAsJsonAsync($"/api/technical/tickets/{id}/record",
            new { reproductionSteps = "Book, wait for 24 h reminder", rootCause = "Provider token expired" }));
        Assert.Equal("Provider token expired", saved.GetProperty("record").GetProperty("rootCause").GetString());
        Assert.Equal(HttpStatusCode.BadRequest,
            (await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/resolve", new { })).StatusCode);

        await tech.PutAsJsonAsync($"/api/technical/tickets/{id}/record", new
        {
            reproductionSteps = "Book, wait for 24 h reminder", rootCause = "Provider token expired",
            permanentFix = "Refresh the token on a schedule", release = "2026.12",
        });
        var linked = await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/work-items",
            new { @ref = "dev-1182", title = "Token refresh", release = "2026.12" });
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var (_, _, other) = await RaiseAsync("Reminders late");
        var related = await Json(await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/links", new { ticket = other.ToString() }));
        Assert.Single(related.GetProperty("links").EnumerateArray());
        Assert.Equal("DEV-1182", Assert.Single(related.GetProperty("workItems").EnumerateArray()).GetProperty("ref").GetString());

        var resolved = await Json(await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/resolve", new { }));
        Assert.Equal(TicketStatuses.Resolved, resolved.GetProperty("status").GetString());
        var t = await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(x => x.Id == id));
        Assert.Contains("Refresh the token", t.Resolution);
        Assert.NotNull(t.ResolvedUtc);

        // The audit log never holds what was written.
        var details = await factory.WithDb(db => db.AuditEvents.AsNoTracking().Where(a => a.Target!.Contains(id.ToString()))
            .Select(a => a.Detail ?? "").ToListAsync());
        Assert.DoesNotContain(details, d => d.Contains("Provider token") || d.Contains("Refresh the token"));
    }

    // ---------- Never to the customer ----------

    [Fact]
    public async Task Technical_cant_message_the_customer()
    {
        var (_, _, id) = await RaiseAsync();
        var (tech, _) = await SignInAsync(factory, StaffRole.Technical);
        var emailsBefore = await factory.WithDb(db => db.SupportOutbox.CountAsync(o => o.TicketId == id));

        Assert.Equal(HttpStatusCode.Forbidden, (await tech.PostAsJsonAsync($"/api/support/tickets/{id}/replies",
            new { text = "Hi, can you send a screenshot?" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/status",
            new { status = "pending-customer" })).StatusCode);

        // Nobody from Support owns it: the question is an internal note and the status stays.
        var before = (await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(x => x.Id == id))).Status;
        var asked = await Json(await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/request-info",
            new { question = "Which phone model is the practice using?" }));
        Assert.Equal(before, asked.GetProperty("status").GetString());
        var note = await factory.WithDb(db => db.SupportMessages.AsNoTracking().Where(m => m.TicketId == id)
            .OrderByDescending(m => m.Id).FirstAsync());
        Assert.Equal(MessageVisibility.Internal, note.Visibility);
        Assert.Contains("Which phone model", note.Text);
        Assert.Equal(emailsBefore, await factory.WithDb(db => db.SupportOutbox.CountAsync(o => o.TicketId == id)));

        // With a Support owner it moves to Pending customer, still only as an internal note.
        var support = await factory.SeedStaff(StaffRole.Support);
        await factory.WithDb(db => db.SupportTickets.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AssigneeId, support.Id)));
        var pending = await Json(await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/request-info",
            new { question = "Ask for the time the reminder should have gone out." }));
        Assert.Equal(TicketStatuses.PendingCustomer, pending.GetProperty("status").GetString());
        Assert.True(pending.GetProperty("ownerIsSupport").GetBoolean());
        Assert.Equal(0, await factory.WithDb(db => db.SupportMessages.CountAsync(m => m.TicketId == id &&
            m.From == MessageFrom.Support && m.Visibility == MessageVisibility.Public)));
        Assert.Equal(0, await factory.WithDb(db => db.SupportOutbox.CountAsync(o => o.TicketId == id && o.Kind == OutboxKinds.Email)));

        // Statuses technical staff may set.
        var third = await Json(await tech.PostAsJsonAsync($"/api/technical/tickets/{id}/status", new { status = "pending-third-party" }));
        Assert.Equal(TicketStatuses.PendingThirdParty, third.GetProperty("status").GetString());
    }
}
