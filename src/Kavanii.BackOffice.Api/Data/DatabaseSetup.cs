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
        var connectionString = configuration.GetConnectionString("BackOffice");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings:BackOffice is not set.");

        if (string.Equals(provider, Postgres, StringComparison.OrdinalIgnoreCase))
            options.UseNpgsql(connectionString);
        else if (string.Equals(provider, Sqlite, StringComparison.OrdinalIgnoreCase))
            options.UseSqlite(connectionString);
        else
            throw new InvalidOperationException("Database:Provider must be Postgres or Sqlite.");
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
