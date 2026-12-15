using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Marketing;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Tests;

public class CalendlyEmailParseTests
{
    internal const string Subject = "New Event: Mark McAuliffe - 10:30am Thu, 17 Dec 2026 - Kavanii Product Demo & Q/A";

    internal static string Body(string email = "mark@physio.example") =>
        BodyWith(email, email == "mark@physio.example" ? "+61 412 345 678" : PhoneFor(email));

    /// <summary>A phone number of the test's own, so leads from different tests don't merge by phone.</summary>
    private static string PhoneFor(string email) => $"+61 4{(uint)email.GetHashCode() % 100_000_000:00000000}";

    private static string BodyWith(string email, string phone) => $"""
        Hi Santhamuthu,

        A new event has been scheduled.

        Event Type:
        Kavanii Product Demo & Q/A

        Invitee:
        Mark McAuliffe

        Invitee Email:
        {email}

        Text Reminder Number:
        {phone}

        Event Date/Time:
        10:30am - Thursday, 17 December 2026 (Australian Eastern Daylight Time)

        Location:
        This is a Google Meet web conference.

        Invitee Time Zone:
        Australian Eastern Daylight Time

        Questions:
        What is your practice name?
        Harbourside Physio
        Anything that will help prepare for our meeting?
        Three physios, moving off our current system.

        View event in Calendly
        https://calendly.com/scheduled_events/abc
        """;

    [Fact]
    public void Reads_the_invitee_the_time_and_the_answers()
    {
        var b = CalendlyEmails.Parse(Subject, Body())!;
        Assert.Equal("Mark McAuliffe", b.InviteeName);
        Assert.Equal("mark@physio.example", b.InviteeEmail);
        Assert.Equal("+61 412 345 678", b.Phone);
        Assert.Equal("Kavanii Product Demo & Q/A", b.EventType);
        Assert.Equal(new DateTime(2026, 12, 16, 23, 30, 0, DateTimeKind.Utc), b.StartUtc); // Sydney is UTC+11 in December
        Assert.Equal("Harbourside Physio", b.PracticeName);
        Assert.Contains("Three physios", b.Answers);
        Assert.DoesNotContain("calendly.com", b.Answers);
        Assert.Equal("Santhamuthu", b.HostFirstName);
    }

    [Fact]
    public void Falls_back_to_the_subject_when_the_body_has_no_labels()
    {
        var b = CalendlyEmails.Parse(Subject, "Mark booked a call. Contact: mark@physio.example (via notifications@calendly.com)")!;
        Assert.Equal("Mark McAuliffe", b.InviteeName);
        Assert.Equal("mark@physio.example", b.InviteeEmail);
        Assert.Equal("Kavanii Product Demo & Q/A", b.EventType);
        Assert.Equal(new DateTime(2026, 12, 16, 23, 30, 0, DateTimeKind.Utc), b.StartUtc);
        Assert.Null(b.PracticeName);
    }

    [Theory]
    [InlineData("Re: New Event")]
    [InlineData("Reminder: Mark McAuliffe - 10:30am Thu, 17 Dec 2026 - Demo")]
    [InlineData(null)]
    public void Only_bookings_moves_and_cancellations_are_read(string? subject) => Assert.Null(CalendlyEmails.Parse(subject, Body()));

    [Theory]
    [InlineData("New Event: Mark - 10:30am Thu, 17 Dec 2026 - Demo", CalendlyKind.New)]
    [InlineData("Updated Event: Mark - 10:30am Thu, 17 Dec 2026 - Demo", CalendlyKind.Rescheduled)]
    [InlineData("Rescheduled: Mark - 10:30am Thu, 17 Dec 2026 - Demo", CalendlyKind.Rescheduled)]
    [InlineData("Canceled: Mark - 10:30am Thu, 17 Dec 2026 - Demo", CalendlyKind.Canceled)]
    [InlineData("Cancelled Event: Mark - 10:30am Thu, 17 Dec 2026 - Demo", CalendlyKind.Canceled)]
    public void Tells_the_kind_from_the_subject(string subject, CalendlyKind kind)
    {
        var b = CalendlyEmails.Parse(subject, Body())!;
        Assert.Equal(kind, b.Kind);
        Assert.Equal("Mark McAuliffe", b.InviteeName);
    }

    [Fact]
    public void Reads_the_cancellation_reason_and_whether_it_was_to_reschedule()
    {
        var text = Body() + "\nCancellation reason:\nSomething came up at the clinic.\n";
        var cancel = CalendlyEmails.Parse("Canceled: Mark McAuliffe - 10:30am Thu, 17 Dec 2026 - Demo", text)!;
        Assert.Equal("Something came up at the clinic.", cancel.CancelReason);
        Assert.False(cancel.CanceledToReschedule);
        var moved = CalendlyEmails.Parse("Canceled: Mark McAuliffe - 10:30am Thu, 17 Dec 2026 - Demo",
            Body() + "\nCancellation reason:\nRescheduled by the invitee\n")!;
        Assert.True(moved.CanceledToReschedule);
    }

    [Fact]
    public void A_booking_without_an_invitee_email_is_not_read() =>
        Assert.Null(CalendlyEmails.Parse(Subject, "Invitee:\nMark\n\nSent by notifications@calendly.com"));

    [Theory]
    [InlineData("2:00pm - Monday, 4 January 2027 (Australian Western Standard Time)", 2027, 1, 4, 6, 0)]
    [InlineData("9am - Friday, 18 December 2026 (Australia/Brisbane)", 2026, 12, 17, 23, 0)]
    [InlineData("11:15am - Thursday, December 17, 2026 (GMT+10:30)", 2026, 12, 17, 0, 45)]
    public void Reads_the_time_in_its_zone(string when, int y, int mo, int d, int h, int mi) =>
        Assert.Equal(new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc), CalendlyEmails.StartUtc(when));

    [Theory]
    [InlineData("notifications@calendly.com", true)]
    [InlineData("no-reply@mail.calendly.com", true)]
    [InlineData("someone@notcalendly.com", false)]
    [InlineData("calendly.com@evil.test", false)]
    public void Knows_calendly_senders(string from, bool expected) => Assert.Equal(expected, CalendlyEmails.IsFromCalendly(from));
}

/// <summary>Email in: a Calendly booking becomes a lead at Demo booked, not a ticket.</summary>
public sealed class CalendlyLeadInboundTests(BackOfficeFactory factory) : IClassFixture<BackOfficeFactory>
{
    private static async Task<JsonElement> Json(HttpResponseMessage r) =>
        (await r.Content.ReadFromJsonAsync<JsonElement>());

    private static string MessageId() => $"<{Guid.NewGuid():N}@calendly.example.test>";

    [Fact]
    public async Task A_vouched_for_booking_becomes_a_demo_booked_lead_once()
    {
        var client = factory.Client(withHeader: false);
        var email = $"mark.{Guid.NewGuid():N}@physio.example";
        var body = new
        {
            from = "notifications@calendly.com", fromName = "Calendly", subject = CalendlyEmailParseTests.Subject,
            text = CalendlyEmailParseTests.Body(email), messageId = MessageId(), authenticated = true,
        };
        var result = await Json(await EmailInboundTests.Send(client, body));
        Assert.Equal(JsonValueKind.Null, result.GetProperty("ticketId").ValueKind);
        var leadId = result.GetProperty("leadId").GetGuid();

        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == leadId));
        Assert.Equal(LeadStatuses.DemoBooked, lead.Status);
        Assert.Equal("Harbourside Physio", lead.PracticeName);
        Assert.Equal("Mark McAuliffe", lead.ContactName);
        Assert.Equal(email, lead.ContactEmail);
        Assert.Equal(new DateTime(2026, 12, 16, 23, 30, 0, DateTimeKind.Utc), lead.DemoAtUtc);
        Assert.Equal(lead.DemoAtUtc, lead.NextActionDueUtc);
        Assert.Equal(1, lead.IntentDemoRequests);
        Assert.False(await factory.WithDb(db => db.SupportMessages.AnyAsync(m => m.Text.Contains(email))));

        // The same booking again (a re-delivery) changes nothing.
        var again = await Json(await EmailInboundTests.Send(client, body with { messageId = MessageId() }));
        Assert.Equal(leadId, again.GetProperty("leadId").GetGuid());
        Assert.Equal(1, await factory.WithDb(db => db.Set<Lead>().CountAsync(l => l.ContactEmail == email)));
        Assert.Equal(1, await factory.WithDb(db => db.Set<Lead>().Where(l => l.Id == leadId).Select(l => l.IntentDemoRequests).SingleAsync()));
    }

    private static object Calendly(string subject, string text) => new
    {
        from = "notifications@calendly.com", fromName = "Calendly", subject, text, messageId = MessageId(), authenticated = true,
    };

    private static string Moved(string when, string email) => CalendlyEmailParseTests.Body(email)
        .Replace("10:30am - Thursday, 17 December 2026 (Australian Eastern Daylight Time)", when);

    [Fact]
    public async Task A_move_changes_the_demo_time_and_a_cancellation_sends_it_back_to_follow_up()
    {
        var client = factory.Client(withHeader: false);
        var email = $"move.{Guid.NewGuid():N}@physio.example";
        var leadId = (await Json(await EmailInboundTests.Send(client,
            Calendly(CalendlyEmailParseTests.Subject, CalendlyEmailParseTests.Body(email))))).GetProperty("leadId").GetGuid();

        // Moved to Friday 2pm: the time changes, and it isn't counted as a second demo request.
        var newWhen = "2:00pm - Friday, 18 December 2026 (Australian Eastern Daylight Time)";
        var moved = await Json(await EmailInboundTests.Send(client,
            Calendly("Updated Event: Mark McAuliffe - 2:00pm Fri, 18 Dec 2026 - Kavanii Product Demo & Q/A", Moved(newWhen, email))));
        Assert.Equal(leadId, moved.GetProperty("leadId").GetGuid());
        var lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == leadId));
        Assert.Equal(new DateTime(2026, 12, 18, 3, 0, 0, DateTimeKind.Utc), lead.DemoAtUtc);
        Assert.Equal(LeadStatuses.DemoBooked, lead.Status);
        Assert.Equal(1, lead.IntentDemoRequests);

        // The old slot's cancellation (sent as part of the move) is only noted.
        await EmailInboundTests.Send(client, Calendly("Canceled: Mark McAuliffe - 10:30am Thu, 17 Dec 2026 - Kavanii Product Demo & Q/A",
            CalendlyEmailParseTests.Body(email) + "\nCancellation reason:\nRescheduled\n"));
        lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == leadId));
        Assert.Equal(LeadStatuses.DemoBooked, lead.Status);
        Assert.NotNull(lead.DemoAtUtc);

        // Cancelling the booked slot takes the demo off and asks for a rebook.
        var cancelled = await Json(await EmailInboundTests.Send(client,
            Calendly("Canceled: Mark McAuliffe - 2:00pm Fri, 18 Dec 2026 - Kavanii Product Demo & Q/A",
                Moved(newWhen, email) + "\nCancellation reason:\nClinic is too busy this week.\n")));
        Assert.Equal(leadId, cancelled.GetProperty("leadId").GetGuid());
        Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("ticketId").ValueKind);
        lead = await factory.WithDb(db => db.Set<Lead>().AsNoTracking().SingleAsync(l => l.Id == leadId));
        Assert.Equal(LeadStatuses.FollowUp, lead.Status);
        Assert.Null(lead.DemoAtUtc);
        Assert.Contains("rebook", lead.NextAction);
        Assert.Contains("Clinic is too busy", lead.NextAction);
        Assert.False(await factory.WithDb(db => db.SupportMessages.AnyAsync(m => m.Text.Contains(email))));
    }

    [Fact]
    public async Task A_cancellation_with_no_lead_stays_a_ticket()
    {
        var client = factory.Client(withHeader: false);
        var email = $"nolead.{Guid.NewGuid():N}@physio.example";
        var result = await Json(await EmailInboundTests.Send(client,
            Calendly("Canceled: Mark McAuliffe - 10:30am Thu, 17 Dec 2026 - Demo", CalendlyEmailParseTests.Body(email))));
        Assert.NotEqual(JsonValueKind.Null, result.GetProperty("ticketId").ValueKind);
        Assert.False(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.ContactEmail == email)));
    }

    [Fact]
    public async Task A_booking_the_provider_did_not_vouch_for_stays_a_ticket()
    {
        var client = factory.Client(withHeader: false);
        var email = $"faked.{Guid.NewGuid():N}@physio.example";
        var result = await Json(await EmailInboundTests.Send(client, new
        {
            from = "notifications@calendly.com", subject = CalendlyEmailParseTests.Subject,
            text = CalendlyEmailParseTests.Body(email), messageId = MessageId(),
        }));
        Assert.NotEqual(JsonValueKind.Null, result.GetProperty("ticketId").ValueKind);
        Assert.False(await factory.WithDb(db => db.Set<Lead>().AnyAsync(l => l.ContactEmail == email)));
    }
}
