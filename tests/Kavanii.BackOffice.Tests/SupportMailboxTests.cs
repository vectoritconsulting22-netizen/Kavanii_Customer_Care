using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The Microsoft 365 support mailbox: new mail becomes tickets, replies thread, junk is ignored.</summary>
public sealed class SupportMailboxTests
{
    private const string Mailbox = "contactsupport@kavanii.test";

    /// <summary>A pretend Microsoft: sign-in, the inbox messages it's given, and their attachments.</summary>
    private sealed class FakeGraph : HttpMessageHandler
    {
        public List<object> Messages { get; } = [];
        public Dictionary<string, object[]> Attachments { get; } = [];
        public List<string> Urls { get; } = [];
        public List<(string ContentType, string Mime)> Sent { get; } = [];
        public HttpStatusCode TokenStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode MailStatus { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Urls.Add(url);
            if (url.Contains("/oauth2/v2.0/token"))
                return Task.FromResult(Reply(TokenStatus, new { access_token = "token-1", expires_in = 3600 }));
            if (request.Headers.Authorization?.Parameter != "token-1") return Task.FromResult(Reply(HttpStatusCode.Unauthorized, new { }));
            if (MailStatus != HttpStatusCode.OK) return Task.FromResult(Reply(MailStatus, new { }));
            if (url.EndsWith("/sendMail") && request.Method == HttpMethod.Post)
            {
                // Graph's MIME send: the body is the whole email, base64.
                var raw = request.Content!.ReadAsStringAsync(ct).GetAwaiter().GetResult();
                Sent.Add((request.Content.Headers.ContentType!.MediaType!, Encoding.UTF8.GetString(Convert.FromBase64String(raw))));
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
            }
            if (url.Contains("/attachments"))
            {
                var id = url.Split("/messages/")[1].Split('/')[0];
                return Task.FromResult(Reply(HttpStatusCode.OK, new { value = Attachments.GetValueOrDefault(id, []) }));
            }
            if (url.Contains("/mailFolders/inbox/messages"))
                return Task.FromResult(Reply(HttpStatusCode.OK, new { value = Messages }));
            if (url.Contains("/mailFolders/inbox"))
                return Task.FromResult(Reply(HttpStatusCode.OK, new { totalItemCount = 12, unreadItemCount = 3 }));
            return Task.FromResult(Reply(HttpStatusCode.NotFound, new { }));
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, object body) =>
            new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }

    private static object Message(string id, string from, string subject, string text, string? messageId = null,
        bool attachments = false, params (string Name, string Value)[] headers) => new
    {
        id,
        subject,
        from = new { emailAddress = new { address = from, name = "Pat Customer" } },
        receivedDateTime = DateTime.UtcNow.ToString("o"),
        internetMessageId = messageId ?? $"<{id}@mail.test>",
        hasAttachments = attachments,
        body = new { contentType = "text", content = text },
        internetMessageHeaders = headers.Select(h => new { name = h.Name, value = h.Value }).ToArray(),
    };

    private static BackOfficeFactory Factory(FakeGraph graph)
    {
        var factory = new BackOfficeFactory { GraphHandler = graph };
        factory.Settings[MailboxSettings.AddressKey] = Mailbox;
        factory.Settings[MailboxSettings.TenantKey] = "tenant-1";
        factory.Settings[MailboxSettings.ClientIdKey] = "client-1";
        factory.Settings[MailboxSettings.SecretKey] = "secret-1";
        return factory;
    }

    private static async Task<MailboxCheckResult?> Check(BackOfficeFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await SupportMailboxReader.CheckAsync(scope.ServiceProvider, CancellationToken.None);
    }

    [Fact]
    public async Task New_mail_becomes_a_ticket_once_and_replies_thread_onto_it()
    {
        var graph = new FakeGraph();
        using var factory = Factory(graph);
        var pdf = Convert.ToBase64String(Encoding.ASCII.GetBytes("%PDF-1.4\n%test\n"));
        graph.Messages.Add(Message("m1", "Pat@Clinic.test", "Invoices won't export", "Hi, the export button does nothing.",
            attachments: true));
        graph.Attachments["m1"] =
        [
            new Dictionary<string, object?> { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = "error.pdf", ["contentType"] = "application/pdf", ["isInline"] = false, ["contentBytes"] = pdf },
            new Dictionary<string, object?> { ["@odata.type"] = "#microsoft.graph.fileAttachment", ["name"] = "logo.png", ["contentType"] = "image/png", ["isInline"] = true, ["contentBytes"] = pdf },
        ];

        var first = await Check(factory);
        Assert.Equal(new MailboxCheckResult(1, 0, 0, null), first);
        // Only new mail is read: the inbox is asked for messages from the first check onwards.
        Assert.Contains(graph.Urls, u => u.Contains("receivedDateTime%20ge%20") && u.Contains("contactsupport%40kavanii.test"));

        var ticket = await factory.WithDb(db => db.SupportTickets.AsNoTracking().SingleAsync(t => t.RequesterEmail == "pat@clinic.test"));
        Assert.Equal("Invoices won't export", ticket.Subject);
        Assert.Equal(TicketSources.Email, ticket.Source);
        Assert.Null(ticket.PracticeId);
        var files = await factory.WithDb(db => db.SupportAttachments.AsNoTracking().Where(a => a.TicketId == ticket.Id).Select(a => a.FileName).ToListAsync());
        Assert.Equal(["error.pdf"], files);

        // The same message seen again (the next check overlaps the last) is not a second ticket.
        Assert.Equal(new MailboxCheckResult(0, 0, 0, null), await Check(factory));

        graph.Messages.Clear();
        graph.Messages.Add(Message("m2", "pat@clinic.test", $"RE: [{ticket.NumberText}] Invoices won't export", "Still broken, sorry."));
        Assert.Equal(new MailboxCheckResult(0, 1, 0, null), await Check(factory));
        var texts = await factory.WithDb(db => db.SupportMessages.AsNoTracking().Where(m => m.TicketId == ticket.Id).Select(m => m.Text).ToListAsync());
        Assert.Contains("Still broken, sorry.", texts);
        Assert.Equal(1, await factory.WithDb(db => db.SupportTickets.CountAsync(t => t.RequesterEmail == "pat@clinic.test")));

        var cursor = await factory.WithDb(db => db.Set<MailboxCursor>().AsNoTracking().SingleAsync());
        Assert.Equal((1, 1), (cursor.TicketsCreated, cursor.RepliesAdded));
    }

    [Fact]
    public async Task Auto_replies_bounces_bulk_mail_and_our_own_mail_are_ignored()
    {
        var graph = new FakeGraph();
        using var factory = Factory(graph);
        graph.Messages.Add(Message("a1", "away@clinic.test", "Out of office", "Back Monday.", null, false, ("Auto-Submitted", "auto-replied")));
        graph.Messages.Add(Message("a2", "MAILER-DAEMON@clinic.test", "Undeliverable", "Bounce."));
        graph.Messages.Add(Message("a3", "news@vendor.test", "Our newsletter", "Deals!", null, false, ("Precedence", "bulk")));
        graph.Messages.Add(Message("a4", Mailbox, "Loop", "Sent by the mailbox itself."));
        graph.Messages.Add(Message("a5", "support@kavanii.test", "Desk copy", "Sent by the desk."));

        Assert.Equal(new MailboxCheckResult(0, 0, 5, null), await Check(factory));
        Assert.Equal(0, await factory.WithDb(db => db.SupportTickets.CountAsync(t => t.Source == TicketSources.Email)));
    }

    [Fact]
    public async Task A_refused_sign_in_is_recorded_and_shown_without_the_secret()
    {
        var graph = new FakeGraph { TokenStatus = HttpStatusCode.Unauthorized };
        using var factory = Factory(graph);

        var result = await Check(factory);
        Assert.NotNull(result?.Error);
        Assert.DoesNotContain("secret-1", result!.Error);

        var admin = await factory.SignedInClient(StaffRole.Admin);
        var settings = await (await admin.GetAsync("/api/marketing/settings")).Content.ReadFromJsonAsync<JsonElement>();
        var group = settings.GetProperty("groups").EnumerateArray().Single(g => g.GetProperty("id").GetString() == "support-mailbox");
        Assert.False(group.GetProperty("connected").GetBoolean());
        Assert.Contains("Not reading", group.GetProperty("status").GetString());
        Assert.All(group.GetProperty("fields").EnumerateArray().Where(f => f.GetProperty("secret").GetBoolean()),
            f => Assert.Equal(JsonValueKind.Null, f.GetProperty("value").ValueKind));

        graph.TokenStatus = HttpStatusCode.OK;
        var test = await (await admin.PostAsync("/api/marketing/settings/test/support-mailbox", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(test.GetProperty("ok").GetBoolean());
        Assert.Contains(Mailbox, test.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Nothing_happens_until_the_mailbox_is_set_up()
    {
        var graph = new FakeGraph();
        using var factory = new BackOfficeFactory { GraphHandler = graph };
        Assert.Null(await Check(factory));
        Assert.Empty(graph.Urls);
    }

    [Theory]
    [InlineData("spf=pass smtp.mailfrom=clinic.test; dkim=pass header.d=clinic.test;dmarc=pass action=none header.from=clinic.test;compauth=pass", true)]
    [InlineData("spf=fail smtp.mailfrom=clinic.test; dmarc=fail action=quarantine header.from=clinic.test", false)]
    [InlineData("dmarc=pass action=none header.from=other.test", false)]
    public void Only_a_dmarc_pass_for_the_senders_own_domain_counts_as_authenticated(string header, bool expected) =>
        Assert.Equal(expected, MicrosoftMailbox.Authenticated("pat@clinic.test", [header]));

    private static RoutedEmailSender Sender(BackOfficeFactory factory, bool realAllowed = true) => new(
        factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<EmailOptions>>(),
        factory.Services.GetRequiredService<IConfiguration>(), factory.Services.GetRequiredService<MicrosoftMailbox>(),
        factory.Emails, realAllowed);

    private const string Crlf = "\r\n";

    private static string Body(string mime)
    {
        var parts = mime.Split(Crlf + Crlf, 2);
        return Encoding.UTF8.GetString(Convert.FromBase64String(parts[1].Replace(Crlf, "")));
    }

    [Fact]
    public async Task Replies_go_out_through_Microsoft_Graph_from_the_mailbox_with_threading_headers()
    {
        var graph = new FakeGraph();
        using var factory = Factory(graph);
        factory.Settings[MailboxSettings.SendMailKey] = "true";
        var sender = Sender(factory);
        Assert.Equal("graph", sender.Route);
        Assert.True(sender.SendsRealEmail);

        await sender.SendAsync(new OutboundEmail("pat@clinic.test", "Pat Customer", "[KAV-2026-000001] Can't print",
            "Hi Pat,\nTry this.\n\nSam, Kavanii support", "<kav-1001-5-abc@kavanii.test>", "<orig-1@mail.test>",
            ["cc@clinic.test"]), CancellationToken.None);

        var (type, mime) = Assert.Single(graph.Sent);
        Assert.Equal("text/plain", type);
        Assert.Contains(graph.Urls, u => u.EndsWith($"/users/{Uri.EscapeDataString(Mailbox)}/sendMail"));
        Assert.Contains($"From: \"Kavanii Support\" <{Mailbox}>" + Crlf, mime);
        Assert.Contains("To: \"Pat Customer\" <pat@clinic.test>" + Crlf, mime);
        Assert.Contains("Cc: cc@clinic.test" + Crlf, mime);
        Assert.Contains("Subject: [KAV-2026-000001] Can't print" + Crlf, mime);
        Assert.Contains("Message-ID: <kav-1001-5-abc@kavanii.test>" + Crlf, mime);
        Assert.Contains("In-Reply-To: <orig-1@mail.test>" + Crlf, mime);
        Assert.Contains("References: <orig-1@mail.test>" + Crlf, mime);
        Assert.Equal("Hi Pat," + Crlf + "Try this." + Crlf + Crlf + "Sam, Kavanii support", Body(mime));
        Assert.Empty(factory.Emails.Sent); // sent for real, not just logged

        // Without the switch it's SMTP when set up, else logged only.
        using var off = Factory(new FakeGraph());
        Assert.Equal("log", Sender(off).Route);
        // Development and Testing never send for real.
        Assert.Equal("log", Sender(factory, realAllowed: false).Route);
    }

    [Fact]
    public async Task A_refused_send_says_to_grant_Mail_Send()
    {
        var graph = new FakeGraph { MailStatus = HttpStatusCode.Forbidden };
        using var factory = Factory(graph);
        factory.Settings[MailboxSettings.SendMailKey] = "true";
        var error = await Assert.ThrowsAsync<MailboxException>(() => Sender(factory).SendAsync(
            new OutboundEmail("pat@clinic.test", null, "Hi", "Text", "<m-1@kavanii.test>", null), CancellationToken.None));
        Assert.Contains("Mail.Send", error.Message);
        Assert.DoesNotContain("secret-1", error.Message);
    }

    [Fact]
    public void Customer_text_can_not_add_headers_and_non_ascii_is_encoded()
    {
        var mime = MimeText.Build(Mailbox, "Kavanii Support", new OutboundEmail("pat@clinic.test", "Zoë \"Pat\" O'Neil",
            "Résumé of my issue" + Crlf + "Bcc: evil@attacker.test", "Body ✓", "<m-2@kavanii.test>", null), DateTimeOffset.UtcNow);
        var headers = mime.Split(Crlf + Crlf, 2)[0];
        Assert.DoesNotContain(Crlf + "Bcc:", headers);
        Assert.Contains("Subject: =?utf-8?B?", headers);
        Assert.Contains("To: =?utf-8?B?", headers);
        var subject = string.Concat(headers.Split("Subject: ")[1].Split(Crlf + "Date:")[0].Split(Crlf + " ")
            .Select(w => Encoding.UTF8.GetString(Convert.FromBase64String(w["=?utf-8?B?".Length..^2]))));
        Assert.Equal("Résumé of my issue  Bcc: evil@attacker.test", subject);
        Assert.Equal("Body ✓", Body(mime));
    }
}
