using Kavanii.BackOffice.Api.Data;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Kavanii.BackOffice.Tests;

/// <summary>Where the database connection comes from: the explicit setting, or Vercel's Neon variables by prefix.</summary>
public sealed class DatabaseSetupTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static Dictionary<string, string?> Neon(string prefix = "BACKOFFICE") => new()
    {
        ["Database:EnvPrefix"] = prefix,
        [$"{prefix}_PGHOST"] = "ep-x-pooler.ap-southeast-2.aws.neon.tech",
        [$"{prefix}_PGHOST_UNPOOLED"] = "ep-x.ap-southeast-2.aws.neon.tech",
        [$"{prefix}_PGDATABASE"] = "neondb",
        [$"{prefix}_PGUSER"] = "neondb_owner",
        [$"{prefix}_PGPASSWORD"] = "p;w=\"d",
    };

    [Fact]
    public void The_neon_variables_make_a_connection_on_the_unpooled_host_with_ssl()
    {
        var built = new NpgsqlConnectionStringBuilder(DatabaseSetup.ConnectionString(Config(Neon())));
        Assert.Equal("ep-x.ap-southeast-2.aws.neon.tech", built.Host);
        Assert.Equal("neondb", built.Database);
        Assert.Equal("neondb_owner", built.Username);
        Assert.Equal("p;w=\"d", built.Password);
        Assert.Equal(SslMode.Require, built.SslMode);
        Assert.Equal(60, built.ConnectionIdleLifetime); // closed before Neon stops an idle database
    }

    [Fact]
    public void Without_an_unpooled_host_the_pooled_one_is_used()
    {
        var values = Neon();
        values.Remove("BACKOFFICE_PGHOST_UNPOOLED");
        var built = new NpgsqlConnectionStringBuilder(DatabaseSetup.ConnectionString(Config(values)));
        Assert.Equal("ep-x-pooler.ap-southeast-2.aws.neon.tech", built.Host);
    }

    [Fact]
    public void An_explicit_connection_string_wins_and_nothing_set_gives_none()
    {
        var values = Neon();
        values["ConnectionStrings:BackOffice"] = "Host=elsewhere;Database=db";
        Assert.Equal("Host=elsewhere;Database=db", DatabaseSetup.ConnectionString(Config(values)));
        Assert.Null(DatabaseSetup.ConnectionString(Config(new())));
    }

    [Fact]
    public void A_prefix_with_missing_variables_stops_start_up()
    {
        var values = Neon();
        values.Remove("BACKOFFICE_PGPASSWORD");
        var error = Assert.Throws<InvalidOperationException>(() => DatabaseSetup.ConnectionString(Config(values)));
        Assert.Contains("BACKOFFICE_PGPASSWORD", error.Message);
    }
}
