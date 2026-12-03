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
/// An email to a customer. Text only: the agent's words, the ticket number and a footer. <see cref="Cc"/> holds the
/// ticket's secondary contacts on a "Reply all".
/// </summary>
public sealed record OutboundEmail(string To, string? ToName, string Subject, string Text, string MessageId, string? InReplyTo,
    IReadOnlyList<string>? Cc = null);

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

/// <summary>Sends through the SMTP server in <c>Email:Smtp:*</c>. Used only outside Development and Testing.</summary>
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

public static class EmailSetup
{
    public static IServiceCollection AddSupportEmail(this IServiceCollection services, IConfiguration configuration,
        IHostEnvironment environment)
    {
        services.AddOptions<EmailOptions>().BindConfiguration(EmailOptions.Section);
        services.AddHttpClient(MicrosoftMailbox.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(60));
        services.AddSingleton<MicrosoftMailbox>();
        var smtpHost = configuration["Email:Smtp:Host"];
        var real = !string.IsNullOrWhiteSpace(smtpHost) && !environment.IsDevelopment() && !environment.IsEnvironment("Testing");
        if (real) services.AddSingleton<IEmailSender, SmtpEmailSender>();
        else
        {
            services.AddSingleton<LoggingEmailSender>();
            services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<LoggingEmailSender>());
        }
        return services;
    }
}
