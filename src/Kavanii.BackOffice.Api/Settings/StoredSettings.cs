using Kavanii.BackOffice.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Kavanii.BackOffice.Api.Settings;

/// <summary>
/// A setting saved in the app (Admin → Settings), encrypted with Data Protection. Only keys in
/// <see cref="Marketing.GrowthSettingsCatalog"/> can be saved. The value is never returned to the browser.
/// </summary>
public sealed class StoredSetting
{
    /// <summary>The configuration key, for example <c>Twilio:AuthToken</c>.</summary>
    public string Key { get; set; } = "";

    /// <summary>The protected (encrypted) value.</summary>
    public string Protected { get; set; } = "";

    public string UpdatedBy { get; set; } = "";
    public DateTime UpdatedUtc { get; set; }
}

public sealed class StoredSettingConfiguration : IEntityTypeConfiguration<StoredSetting>
{
    public void Configure(EntityTypeBuilder<StoredSetting> e)
    {
        e.ToTable("StoredSetting");
        e.HasKey(x => x.Key);
        e.Property(x => x.Key).HasMaxLength(200);
        e.Property(x => x.Protected).HasMaxLength(40000).IsRequired();
        e.Property(x => x.UpdatedBy).HasMaxLength(200).IsRequired();
    }
}

/// <summary>
/// Feeds saved settings into the app's configuration (added last, so a value saved in the app wins over the server's
/// environment). Everything that reads <see cref="IConfiguration"/> or <c>IOptionsMonitor</c> sees a change straight
/// away; the few things chosen once at start-up (for example whether support email is real) need a restart.
/// </summary>
public sealed class StoredSettingsStore : IConfigurationSource
{
    public const string ProtectorPurpose = "Kavanii.StoredSettings.v1";

    private readonly StoredSettingsProvider _provider = new();

    public IConfigurationProvider Build(IConfigurationBuilder builder) => _provider;

    /// <summary>The keys saved in the app right now (not their values).</summary>
    public IReadOnlyCollection<string> Keys => _provider.CurrentKeys;

    /// <summary>When the newest saved value changed, and how many there are (for spotting changes made elsewhere).</summary>
    public (DateTime? Newest, int Count) Stamp { get; private set; }

    /// <summary>Reads every saved setting and swaps them into configuration in one go.</summary>
    public async Task LoadAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        var protector = scope.ServiceProvider.GetRequiredService<IDataProtectionProvider>().CreateProtector(ProtectorPurpose);
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger<StoredSettingsStore>();
        List<StoredSetting> rows;
        try { rows = await db.Set<StoredSetting>().AsNoTracking().ToListAsync(ct); }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException)
        {
            // An older local database without the table (SQLite isn't migrated): carry on with the server's settings.
            logger.LogWarning("Saved settings couldn't be read ({Type}). Using the server's settings only.", ex.GetType().Name);
            return;
        }
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            try { data[row.Key] = protector.Unprotect(row.Protected); }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // The key ring changed (for example a new server without the old keys). Never fatal: say which setting.
                logger.LogWarning("The saved setting {Key} couldn't be decrypted. Enter it again in Admin → Settings.", row.Key);
            }
        }
        Stamp = (rows.Count == 0 ? null : rows.Max(r => r.UpdatedUtc), rows.Count);
        _provider.Replace(data);
    }

    /// <summary>Whether another server has changed the saved settings since they were loaded here.</summary>
    public async Task<bool> ChangedAsync(BackOfficeDbContext db, CancellationToken ct)
    {
        var set = db.Set<StoredSetting>().AsNoTracking();
        var count = await set.CountAsync(ct);
        var newest = count == 0 ? (DateTime?)null : await set.MaxAsync(s => s.UpdatedUtc, ct);
        return (newest, count) != Stamp;
    }

    private sealed class StoredSettingsProvider : ConfigurationProvider
    {
        public IReadOnlyCollection<string> CurrentKeys => Data.Keys.ToList();

        public void Replace(IDictionary<string, string?> data)
        {
            Data = new Dictionary<string, string?>(data, StringComparer.OrdinalIgnoreCase);
            OnReload();
        }
    }
}

/// <summary>
/// Picks up settings saved on another server (several containers can run at once): checks every
/// <c>Settings:RefreshSeconds</c> (default 60; 0 = off) and reloads when something changed. Slower when nobody is
/// using the Back Office (<see cref="Infrastructure.IdlePacer"/>).
/// </summary>
public sealed class StoredSettingsRefresher(StoredSettingsStore store, IServiceProvider services, IConfiguration config,
    Infrastructure.IdlePacer pacer, ILogger<StoredSettingsRefresher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = config.GetValue("Settings:RefreshSeconds", 60);
        if (seconds <= 0) return;
        var every = TimeSpan.FromSeconds(Math.Max(10, seconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await pacer.WaitAsync(every, stoppingToken); }
            catch (OperationCanceledException) { break; }
            try
            {
                await using var scope = services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
                if (await store.ChangedAsync(db, stoppingToken)) await store.LoadAsync(services, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning("Couldn't check for changed settings: {Type}", ex.GetType().Name);
            }
        }
    }
}
