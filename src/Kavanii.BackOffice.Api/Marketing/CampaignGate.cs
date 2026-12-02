namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>The answer to "can this work go ahead under this campaign?" Status is the HTTP status to return when not allowed.</summary>
public sealed record CampaignGateResult(bool Allowed, int Status, string? Reason, string? CampaignName)
{
    public static CampaignGateResult Ok(string campaignName) => new(true, 200, null, campaignName);

    public static CampaignGateResult No(int status, string reason) => new(false, status, reason, null);
}

/// <summary>
/// Shared by research, prospects, content, email, SMS and reviews: work tied to a campaign may only go ahead when the
/// campaign is approved, not paused and (when a channel is given) includes that channel.
/// </summary>
public interface ICampaignGate
{
    Task<CampaignGateResult> CheckAsync(Guid campaignId, string? channel, CancellationToken ct);
}
