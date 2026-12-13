using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;

namespace Kavanii.BackOffice.Api.Support;

public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>The desk's address replies come from, for example support@kavanii.com.au.</summary>
    public string From { get; set; } = "support@kavanii.com.au";

    public string FromName { get; set; } = "Kavanii Support";

    /// <summary>Shared key the email provider sends in X-Email-Key to POST /webhooks/email. Empty = email in is off.</summary>
    public string? InboundKey { get; set; }

    public SmtpOptions Smtp { get; set; } = new();

    /// <summary>The domain part of Message-IDs the desk makes; from <see cref="From"/>.</summary>
    public string MessageIdDomain => From.Contains('@') ? From[(From.IndexOf('@') + 1)..] : "kavanii.com.au";
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool EnableSsl { get; set; } = true;
}

/// <summary>
/// An email to a customer: the agent's words, who sent it and the ticket block (<see cref="SupportEmailBody"/>), as
/// plain text and, when set, as <see cref="Html"/> too (sent as multipart/alternative). <see cref="Cc"/> holds the
/// ticket's secondary contacts on a "Reply all".
/// </summary>
public sealed record OutboundEmail(string To, string? ToName, string Subject, string Text, string MessageId, string? InReplyTo,
    IReadOnlyList<string>? Cc = null, string? Html = null);

public interface IEmailSender
{
    /// <summary>False for the logging sender: nothing leaves the server.</summary>
    bool SendsRealEmail { get; }

    Task SendAsync(OutboundEmail email, CancellationToken ct);
}

/// <summary>
/// Development, tests, and any server without <c>Email:Smtp:Host</c>: writes who and what subject to the log (never the
/// body) and keeps the last emails in memory for tests. Nothing is sent.
/// </summary>
public sealed class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IEmailSender
{
    public ConcurrentQueue<OutboundEmail> Sent { get; } = new();

    public bool SendsRealEmail => false;

    public Task SendAsync(OutboundEmail email, CancellationToken ct)
    {
        Sent.Enqueue(email);
        // Kept for tests and local runs; large enough that parallel tests never push out an email still being read.
        while (Sent.Count > 5000) Sent.TryDequeue(out _);
        logger.LogInformation("Email not sent (logging only) to {To} (cc {CcCount}): {Subject}", email.To,
            email.Cc?.Count ?? 0, email.Subject);
        return Task.CompletedTask;
    }
}

/// <summary>Sends through the SMTP server in <c>Email:Smtp:*</c> (through <see cref="RoutedEmailSender"/>).</summary>
public sealed class SmtpEmailSender(Microsoft.Extensions.Options.IOptionsMonitor<EmailOptions> options,
    IConfiguration configuration) : IEmailSender
{
    public bool SendsRealEmail => true;

    public async Task SendAsync(OutboundEmail email, CancellationToken ct)
    {
        var o = options.CurrentValue;
        using var message = new MailMessage
        {
            From = new MailAddress(o.From, o.FromName),
            Subject = email.Subject,
            Body = email.Text,
            IsBodyHtml = false,
        };
        if (email.Html is not null)
        {
            var html = AlternateView.CreateAlternateViewFromString(email.Html, System.Text.Encoding.UTF8,
                System.Net.Mime.MediaTypeNames.Text.Html);
            if (SupportEmailBody.UsesLogo(email.Html))
                html.LinkedResources.Add(new LinkedResource(new MemoryStream(SupportEmailBody.Logo), "image/png")
                {
                    ContentId = SupportEmailBody.LogoCid,
                });
            message.AlternateViews.Add(html);
        }
        message.To.Add(new MailAddress(email.To, email.ToName));
        // Replies go to the support mailbox the desk reads (when it's a different address), so they thread onto the ticket.
        var mailbox = MailboxSettings.From(configuration).Address;
        if (mailbox is not null && !mailbox.Equals(o.From, StringComparison.OrdinalIgnoreCase))
            message.ReplyToList.Add(new MailAddress(mailbox, o.FromName));
        foreach (var cc in email.Cc ?? []) message.CC.Add(new MailAddress(cc));
        message.Headers.Add("Message-ID", email.MessageId);
        if (!string.IsNullOrEmpty(email.InReplyTo))
        {
            message.Headers.Add("In-Reply-To", email.InReplyTo);
            message.Headers.Add("References", email.InReplyTo);
        }

        using var client = new SmtpClient(o.Smtp.Host, o.Smtp.Port) { EnableSsl = o.Smtp.EnableSsl };
        if (!string.IsNullOrEmpty(o.Smtp.Username))
            client.Credentials = new NetworkCredential(o.Smtp.Username, o.Smtp.Password);
        await client.SendMailAsync(message, ct);
    }
}

/// <summary>
/// Picks how each customer email goes, so a change on the Settings screen applies straight away: through
/// Microsoft Graph from the support mailbox when <c>Email:Mailbox:SendMail</c> is on and the mailbox is set up, else
/// SMTP when <c>Email:Smtp:Host</c> is set, else logged only. Development and Testing only ever log.
/// </summary>
public sealed class RoutedEmailSender(Microsoft.Extensions.Options.IOptionsMonitor<EmailOptions> options,
    IConfiguration configuration, MicrosoftMailbox mailbox, LoggingEmailSender log, bool realAllowed) : IEmailSender
{
    private readonly SmtpEmailSender _smtp = new(options, configuration);

    public string Route => !realAllowed ? "log"
        : MailboxSettings.From(configuration).SendsMail ? "graph"
        : !string.IsNullOrWhiteSpace(configuration["Email:Smtp:Host"]) ? "smtp"
        : "log";

    public bool SendsRealEmail => Route != "log";

    public Task SendAsync(OutboundEmail email, CancellationToken ct) => Route switch
    {
        "graph" => mailbox.SendAsync(MailboxSettings.From(configuration), options.CurrentValue.FromName, email, ct),
        "smtp" => _smtp.SendAsync(email, ct),
        _ => log.SendAsync(email, ct),
    };
}

public static class EmailSetup
{
    public static IServiceCollection AddSupportEmail(this IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.Section);
        services.AddHttpClient(MicrosoftMailbox.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
        services.AddSingleton<MicrosoftMailbox>();
        var realAllowed = !environment.IsDevelopment() && !environment.IsEnvironment("Testing");
        services.AddSingleton<LoggingEmailSender>();
        services.AddSingleton(sp => new RoutedEmailSender(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<EmailOptions>>(), sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<MicrosoftMailbox>(), sp.GetRequiredService<LoggingEmailSender>(), realAllowed));
        services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<RoutedEmailSender>());
        return services;
    }
}
