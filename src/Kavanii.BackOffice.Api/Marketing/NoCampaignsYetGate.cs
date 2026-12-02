namespace Kavanii.BackOffice.Api.Marketing;

/// <summary>
/// The campaign gate used until the campaigns module registers the real one (it's added with TryAdd, so the real
/// gate wins). It refuses everything: no campaign-tied work can go ahead without approved campaigns.
/// </summary>
public sealed class NoCampaignsYetGate : ICampaignGate
{
    public const string Message = "Campaigns aren't set up on this server yet.";

    public Task<CampaignGateResult> CheckAsync(Guid campaignId, string? channel, CancellationToken ct) =>
        Task.FromResult(CampaignGateResult.No(StatusCodes.Status409Conflict, Message));
}
