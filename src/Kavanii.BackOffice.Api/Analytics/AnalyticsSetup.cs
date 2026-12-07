using Kavanii.BackOffice.Api.Retention;

namespace Kavanii.BackOffice.Api.Analytics;

/// <summary>
/// Service registration for Phase 6: revenue analytics and retention. The nightly work runs from
/// <see cref="Infrastructure.NightlyJobsService"/> (jobs revenue-snapshot and retention-signals).
/// </summary>
public static class AnalyticsSetup
{
    public static IServiceCollection AddAnalyticsAndRetention(this IServiceCollection services)
    {
        services.AddScoped<RevenueSnapshotService>();
        services.AddScoped<RevenueReportService>();
        // Refund sources are added up: Zoho credit notes brought over, and the Stripe refund and credit-note mirror.
        services.AddScoped<IRefundSource, ImportedCreditNoteRefunds>();
        services.AddScoped<IRefundSource, StripeRefundsAndCreditNotes>();
        // Cancellation reasons: what the owner picked when cancelling (Phase 4), else the subscription history.
        services.AddScoped<HistoryCancellationReasonSource>();
        services.AddScoped<ICancellationReasonSource, CancellationRecordReasonSource>();
        services.AddScoped<RetentionSignalService>();
        services.AddScoped<RetentionOfferService>();
        return services;
    }
}
