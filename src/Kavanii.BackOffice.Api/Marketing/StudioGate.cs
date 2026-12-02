using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The campaign approval gate backed by <see cref="MarketingProgram"/>: the campaign must exist and not be archived
/// (404), be approved (403), not be paused (409) and, when a channel is given, include it (403).
/// </summary>
public sealed class ProgramCampaignGate(BackOfficeDbContext db) : ICampaignGate
{
    public async Task<CampaignGateResult> CheckAsync(Guid campaignId, string? channel, CancellationToken ct)
    {
        var program = await db.Set<MarketingProgram>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == campaignId, ct);
        return Evaluate(program, channel);
    }

    public static CampaignGateResult Evaluate(MarketingProgram? program, string? channel)
    {
        if (program is null || program.Status == ProgramStatuses.Archived)
            return CampaignGateResult.No(StatusCodes.Status404NotFound, "That campaign wasn't found.");
        if (program.Status != ProgramStatuses.Approved)
            return CampaignGateResult.No(StatusCodes.Status403Forbidden, "This campaign hasn't been approved yet.");
        if (program.Paused)
            return CampaignGateResult.No(StatusCodes.Status409Conflict, "This campaign is paused.");
        if (!string.IsNullOrWhiteSpace(channel) &&
            !program.ChannelList().Contains(channel.Trim(), StringComparer.OrdinalIgnoreCase))
            return CampaignGateResult.No(StatusCodes.Status403Forbidden, $"This campaign doesn't include {channel.Trim()}.");
        return CampaignGateResult.Ok(program.Name);
    }

    /// <summary>The problem response for a refusal, with a code ("campaign_not_found", "campaign_not_approved", "paused", "channel_not_in_campaign").</summary>
    public static IResult Refusal(CampaignGateResult result) => Results.Problem(title: result.Reason,
        statusCode: result.Status,
        extensions: new Dictionary<string, object?>
        {
            ["code"] = result.Status switch
            {
                StatusCodes.Status404NotFound => "campaign_not_found",
                StatusCodes.Status409Conflict => "paused",
                _ => result.Reason?.StartsWith("This campaign doesn't include", StringComparison.Ordinal) == true
                    ? "channel_not_in_campaign"
                    : "campaign_not_approved",
            },
        });
}
