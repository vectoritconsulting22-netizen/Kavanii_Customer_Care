using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Support;

public sealed record ImportSkip(int Row, string Reason);

public sealed record ImportPreviewRow(int Row, string ZohoNumber, string Subject, string Status, string? RequesterEmail,
    string? RequesterName, Guid? PracticeId, string? PracticeName, DateTime CreatedUtc, bool AlreadyImported);

public sealed record ImportResult(bool DryRun, int Rows, int ToImport, int AlreadyImported, IReadOnlyList<ImportSkip> Skipped,
    IReadOnlyDictionary<string, string> Columns, IReadOnlyList<string> IgnoredColumns, IReadOnlyList<ImportPreviewRow> Preview,
    string? Error = null);

/// <summary>
/// Moves Zoho Desk tickets across at the cut-over from Zoho Desk's own ticket export (CSV). Maps the columns that are
/// there, keeps the Zoho ticket number as the external reference (zoho:{number}), and skips anything already imported,
/// so the same file can be uploaded again safely. A dry run shows the same result without saving. No Zoho API calls.
/// </summary>
public sealed class ZohoDeskImport(SupportDesk desk)
{
    public const int PreviewRows = 25;
    public const int MaxRows = 50_000;

    /// <summary>Our field and the Zoho export headers that can hold it, in order of preference.</summary>
    private static readonly (string Field, string[] Headers)[] Map =
    [
        ("number", ["Ticket Number", "Request Id", "Ticket Id", "Ticket ID", "Id"]),
        ("subject", ["Subject", "Ticket Subject"]),
        ("description", ["Description", "Ticket Description", "Content"]),
        ("status", ["Status", "Ticket Status"]),
        ("statusType", ["Status Type"]),
        ("email", ["Email", "Contact Email", "Email Address"]),
        ("contact", ["Contact Name", "Contact", "Customer Name"]),
        ("account", ["Account Name", "Account"]),
        ("created", ["Created Time", "Created Date", "Created On"]),
        ("closed", ["Closed Time", "Closed Date"]),
        ("priority", ["Priority"]),
        ("category", ["Category"]),
        ("resolution", ["Resolution"]),
        ("owner", ["Ticket Owner", "Owner"]),
    ];

    private static readonly string[] DateFormats =
    [
        "dd MMM yyyy hh:mm tt", "d MMM yyyy hh:mm tt", "dd MMM yyyy h:mm tt", "d MMM yyyy h:mm tt", "dd MMM yyyy HH:mm",
        "dd/MM/yyyy HH:mm", "dd/MM/yyyy hh:mm tt", "dd/MM/yyyy", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd",
        "MMM dd, yyyy hh:mm tt", "MMM d, yyyy hh:mm tt",
    ];

    public async Task<ImportResult> RunAsync(string csv, bool dryRun, CancellationToken ct)
    {
        List<string[]> rows;
        try
        {
            rows = Csv.Parse(csv);
        }
        catch (FormatException e)
        {
            return Failed(dryRun, e.Message);
        }
        if (rows.Count < 2) return Failed(dryRun, "The file has no tickets in it (only a header row, or nothing).");
        if (rows.Count - 1 > MaxRows) return Failed(dryRun, $"The file has more than {MaxRows:N0} tickets. Split it and upload each part.");

        var header = rows[0].Select(h => h.Trim().Trim('﻿')).ToArray();
        var columns = new Dictionary<string, int>();
        var mapped = new Dictionary<string, string>();
        foreach (var (field, names) in Map)
        {
            var index = names.Select(n => Array.FindIndex(header, h => string.Equals(h, n, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(i => i >= 0, -1);
            if (index < 0) continue;
            columns[field] = index;
            mapped[field] = header[index];
        }
        // Kavanii's tickets carried the practice id in a custom field ("Practice Ref" or similar).
        var practiceIndex = Array.FindIndex(header, h => h.Contains("practice", StringComparison.OrdinalIgnoreCase) &&
                                                         !h.Contains("name", StringComparison.OrdinalIgnoreCase));
        if (practiceIndex >= 0) mapped["practiceId"] = header[practiceIndex];
        if (!columns.ContainsKey("number"))
            return Failed(dryRun, "This doesn't look like Zoho Desk's ticket export: there's no Ticket Number (or Ticket Id) column.");

        var usedIndexes = columns.Values.Append(practiceIndex).ToHashSet();
        var ignored = header.Where((_, i) => !usedIndexes.Contains(i) && header[i].Length > 0).ToList();

        var db = desk.Db;
        var refs = rows.Skip(1).Select(r => Cell(r, columns["number"])).Where(n => n.Length > 0).Select(n => "zoho:" + n).ToList();
        var existing = new HashSet<string>();
        foreach (var chunk in refs.Chunk(500))
        {
            var list = chunk.ToList();
            existing.UnionWith(await db.SupportTickets.AsNoTracking().Where(t => t.ExternalRef != null && list.Contains(t.ExternalRef))
                .Select(t => t.ExternalRef!).ToListAsync(ct));
        }
        var practiceNames = await db.BillingAccounts.AsNoTracking().ToDictionaryAsync(a => a.PracticeId, a => a.PracticeName, ct);

        var skipped = new List<ImportSkip>();
        var preview = new List<ImportPreviewRow>();
        var seenInFile = new HashSet<string>();
        int toImport = 0, already = 0;
        var sydney = SupportHours.Parse(SupportHours.Default).Zone;

        for (var i = 1; i < rows.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var r = rows[i];
            var rowNumber = i + 1; // as a spreadsheet numbers it, with the header as row 1
            if (r.All(string.IsNullOrWhiteSpace)) continue;

            var zohoNumber = Cell(r, columns["number"]);
            if (zohoNumber.Length == 0)
            {
                skipped.Add(new ImportSkip(rowNumber, "No ticket number."));
                continue;
            }
            if (zohoNumber.Length > 90)
            {
                skipped.Add(new ImportSkip(rowNumber, "The ticket number is too long."));
                continue;
            }
            var externalRef = "zoho:" + zohoNumber;
            if (!seenInFile.Add(externalRef))
            {
                skipped.Add(new ImportSkip(rowNumber, $"Zoho ticket {zohoNumber} is in the file twice; the first one is used."));
                continue;
            }

            var created = Date(Field(r, columns, "created"), sydney);
            if (Field(r, columns, "created").Length > 0 && created is null)
            {
                skipped.Add(new ImportSkip(rowNumber, $"The created date \"{Field(r, columns, "created")}\" isn't a date."));
                continue;
            }
            var subject = SupportText.Clean(Field(r, columns, "subject"), 300) ?? "(no subject)";
            var status = Status(Field(r, columns, "status"), Field(r, columns, "statusType"));
            var email = SupportText.LooksLikeEmail(Field(r, columns, "email")) ? SupportText.Normalise(Field(r, columns, "email")) : null;
            var contact = SupportText.Clean(Field(r, columns, "contact"), 200);
            Guid? practiceId = practiceIndex >= 0 && Guid.TryParse(Cell(r, practiceIndex), out var p) ? p : null;
            var practiceName = practiceId is { } pid && practiceNames.TryGetValue(pid, out var known)
                ? known
                : SupportText.Clean(Field(r, columns, "account"), 300);
            var isAlready = existing.Contains(externalRef);

            if (preview.Count < PreviewRows)
                preview.Add(new ImportPreviewRow(rowNumber, zohoNumber, subject, status, email, contact, practiceId, practiceName,
                    created ?? desk.Now, isAlready));
            if (isAlready)
            {
                already++;
                continue;
            }
            toImport++;
            if (dryRun) continue;

            var createdUtc = created ?? desk.Now;
            var closedUtc = Date(Field(r, columns, "closed"), sydney);
            var description = SupportText.FromHtml(Field(r, columns, "description"));
            var ticket = new SupportTicket
            {
                Subject = subject, Status = status, Source = TicketSources.ZohoImport, ExternalRef = externalRef,
                PracticeId = practiceId, PracticeName = practiceName, RequesterEmail = email, RequesterName = contact ?? email,
                Category = SupportText.Clean(Field(r, columns, "category"), 40), Impact = Impact(Field(r, columns, "priority")),
                CreatedUtc = createdUtc, UpdatedUtc = closedUtc ?? createdUtc,
                SolvedUtc = status is TicketStatuses.Resolved or TicketStatuses.Closed ? closedUtc ?? createdUtc : null,
                ResolvedUtc = status is TicketStatuses.Resolved or TicketStatuses.Closed ? closedUtc ?? createdUtc : null,
                Severity = TicketSeverities.FromImpact(Impact(Field(r, columns, "priority"))),
                ClosedUtc = status == TicketStatuses.Closed ? closedUtc ?? createdUtc : null,
            };
            var first = description.Length == 0 ? null : new SupportMessage
            {
                From = MessageFrom.Customer, AuthorName = contact ?? email ?? "Customer", Text = Cut(description, 20_000),
                Channel = MessageChannels.ZohoImport, CreatedUtc = createdUtc,
            };
            await desk.CreateAsync(ticket, first, [], ct);
            var note = new StringBuilder($"Imported from Zoho Desk ticket #{zohoNumber}");
            if (Field(r, columns, "owner") is { Length: > 0 } owner) note.Append($" (owner in Zoho: {Cut(owner, 100)})");
            note.Append('.');
            if (Field(r, columns, "status") is { Length: > 0 } zohoStatus) note.Append($" Zoho status: {Cut(zohoStatus, 60)}.");
            await desk.AddSystemMessageAsync(ticket, note.ToString(), false, ct);
            if (SupportText.FromHtml(Field(r, columns, "resolution")) is { Length: > 0 } resolution)
                await desk.AddSystemMessageAsync(ticket, "Resolution from Zoho Desk: " + Cut(resolution, 20_000), true, ct);
        }

        return new ImportResult(dryRun, rows.Count - 1, toImport, already, skipped, mapped, ignored, preview);
    }

    private static ImportResult Failed(bool dryRun, string error) =>
        new(dryRun, 0, 0, 0, [], new Dictionary<string, string>(), [], [], error);

    private static string Cell(string[] row, int index) => index >= 0 && index < row.Length ? row[index].Trim() : "";

    private static string Field(string[] row, Dictionary<string, int> columns, string field) =>
        columns.TryGetValue(field, out var i) ? Cell(row, i) : "";

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>Zoho names its own statuses; this reads the common words (and Zoho's Status Type when present).</summary>
    public static string Status(string status, string statusType)
    {
        var s = (status + " " + statusType).ToLowerInvariant();
        if (s.Contains("resolv") || s.Contains("solved")) return TicketStatuses.Resolved;
        if (s.Contains("closed")) return TicketStatuses.Closed;
        if (s.Contains("hold") || s.Contains("wait") || s.Contains("customer") || s.Contains("pending") || s.Contains("await"))
            return TicketStatuses.PendingCustomer;
        return TicketStatuses.New;
    }

    private static string? Impact(string priority) => priority.Trim().ToLowerInvariant() switch
    {
        "urgent" or "critical" => "critical",
        "high" => "high",
        "medium" or "normal" => "medium",
        "low" => "low",
        _ => null,
    };

    /// <summary>Zoho exports dates in the organisation's time zone (Sydney for Kavanii); ISO dates with a zone are taken as they are.</summary>
    public static DateTime? Date(string text, TimeZoneInfo zone)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim();
        if (DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var withZone) &&
            (t.EndsWith('Z') || t.Contains('+') || System.Text.RegularExpressions.Regex.IsMatch(t, @"T.*-\d{2}:?\d{2}$")))
            return withZone.UtcDateTime;
        // Day before month, as Zoho writes Australian dates; never the invariant culture's month-first guess.
        if (DateTime.TryParseExact(t, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var local))
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), zone);
        return null;
    }
}

/// <summary>RFC 4180 CSV: quoted fields, doubled quotes, and line breaks inside quotes.</summary>
public static class Csv
{
    public static List<string[]> Parse(string text)
    {
        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var i = 0;
        if (text.Length > 0 && text[0] == '﻿') i = 1;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else quoted = false;
                }
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"' when field.Length == 0:
                    quoted = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    break;
                case '\r':
                    break;
                case '\n':
                    row.Add(field.ToString());
                    field.Clear();
                    rows.Add([.. row]);
                    row.Clear();
                    break;
                default:
                    field.Append(c);
                    break;
            }
        }
        if (quoted) throw new FormatException("The file ends inside a quoted value, so it may be cut short. Export it again.");
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add([.. row]);
        }
        return rows;
    }
}
