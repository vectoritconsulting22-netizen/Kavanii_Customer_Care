using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Kavanii.BackOffice.Api.Data;

public static class DatabaseSetup
{
    public const string Postgres = "Postgres";
    public const string Sqlite = "Sqlite";

    public static IServiceCollection AddBackOfficeDatabase(this IServiceCollection services)
    {
        // Read configuration when the context is built, so test and environment overrides always apply.
        services.AddDbContext<BackOfficeDbContext>((sp, options) =>
            Configure(options, sp.GetRequiredService<IConfiguration>()));
        return services;
    }

    public static void Configure(DbContextOptionsBuilder options, IConfiguration configuration)
    {
        var provider = configuration["Database:Provider"];
        var connectionString = ConnectionString(configuration);
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:BackOffice is not set (nor Database:EnvPrefix with its <prefix>_PG* variables).");

        if (string.Equals(provider, Postgres, StringComparison.OrdinalIgnoreCase))
            options.UseNpgsql(connectionString);
        else if (string.Equals(provider, Sqlite, StringComparison.OrdinalIgnoreCase))
            options.UseSqlite(connectionString);
        else
            throw new InvalidOperationException("Database:Provider must be Postgres or Sqlite.");
    }

    /// <summary>
    /// ConnectionStrings:BackOffice when set. Otherwise, with Database:EnvPrefix (for example "BACKOFFICE"), a Postgres
    /// connection built from the variables Vercel's Neon integration adds: &lt;prefix&gt;_PGHOST_UNPOOLED (or _PGHOST),
    /// _PGDATABASE, _PGUSER and _PGPASSWORD. Those are secret in Vercel, so nobody has to copy them by hand. The
    /// unpooled host is preferred because migrations at startup take a lock that a transaction pooler doesn't keep.
    /// </summary>
    public static string? ConnectionString(IConfiguration configuration)
    {
        var explicitValue = configuration.GetConnectionString("BackOffice");
        if (!string.IsNullOrWhiteSpace(explicitValue)) return explicitValue;

        var prefix = configuration["Database:EnvPrefix"]?.Trim().TrimEnd('_');
        if (string.IsNullOrEmpty(prefix)) return null;
        string? Var(string name) => configuration[$"{prefix}_{name}"] is { Length: > 0 } v ? v.Trim() : null;

        var host = Var("PGHOST_UNPOOLED") ?? Var("PGHOST");
        var database = Var("PGDATABASE");
        var user = Var("PGUSER");
        var password = Var("PGPASSWORD");
        if (host is null || database is null || user is null || password is null)
            throw new InvalidOperationException(
                $"Database:EnvPrefix is \"{prefix}\" but {prefix}_PGHOST (or {prefix}_PGHOST_UNPOOLED), " +
                $"{prefix}_PGDATABASE, {prefix}_PGUSER and {prefix}_PGPASSWORD aren't all set.");

        return new Npgsql.NpgsqlConnectionStringBuilder
        {
            Host = host,
            Database = database,
            Username = user,
            Password = password,
            SslMode = Npgsql.SslMode.Require,
            // Close unused connections after a minute, well before Neon stops an idle database (5 minutes), so the
            // first query after it wakes never gets a connection Neon has already dropped.
            ConnectionIdleLifetime = 60,
        }.ConnectionString;
    }

    /// <summary>SQLite (local runs and tests): create the schema. PostgreSQL: apply EF Core migrations.</summary>
    public static async Task InitialiseAsync(IServiceProvider services, CancellationToken ct = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        if (db.Database.IsSqlite())
            await db.Database.EnsureCreatedAsync(ct);
        else
            await db.Database.MigrateAsync(ct);
    }
}

/// <summary>Used only by <c>dotnet ef</c>. Migrations are generated for PostgreSQL; no database is contacted.</summary>
public sealed class BackOfficeDesignTimeFactory : IDesignTimeDbContextFactory<BackOfficeDbContext>
{
    public BackOfficeDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<BackOfficeDbContext>()
            .UseNpgsql("Host=localhost;Database=kavanii_backoffice;Username=postgres")
            .Options;
        return new BackOfficeDbContext(options);
    }
}
