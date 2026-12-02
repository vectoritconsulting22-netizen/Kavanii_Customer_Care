namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The fallback <see cref="ICampaignGate"/> until campaigns (briefs) are set up on this server: anything tied to a
/// campaign is refused. Registered with TryAddScoped, so the real gate replaces it when it's registered first.
/// </summary>
public sealed class NoCampaignsYetGate : ICampaignGate
{
    public Task<CampaignGateResult> CheckAsync(Guid campaignId, string? channel, CancellationToken ct) =>
        Task.FromResult(CampaignGateResult.No(StatusCodes.Status409Conflict, "Campaigns aren't set up on this server yet."));
}
