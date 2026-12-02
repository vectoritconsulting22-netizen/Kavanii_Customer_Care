using Kavanii.BackOffice.Api.Cli;
using Kavanii.BackOffice.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Kavanii.BackOffice.Tests;

/// <summary>The first Admin from settings (hosts like Vercel where nobody can run create-staff).</summary>
public sealed class FirstAdminBootstrapTests
{
    private static IConfiguration Config(string? email, string? password) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [FirstAdminBootstrap.EmailKey] = email,
            [FirstAdminBootstrap.PasswordKey] = password,
        }).Build();

    private static async Task<List<StaffUser>> Staff(BackOfficeFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>().StaffUsers.AsNoTracking().ToListAsync();
    }

    private static async Task ClearStaff(BackOfficeFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
        db.StaffUsers.RemoveRange(db.StaffUsers);
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task With_no_staff_it_creates_an_admin_who_must_change_the_password()
    {
        using var factory = new BackOfficeFactory();
        _ = factory.Services;
        await ClearStaff(factory);

        var result = await FirstAdminBootstrap.RunAsync(factory.Services,
            Config(" Owner@Kavanii.com.au ", "a-long-temporary-pass-1"));

        Assert.Contains("Created the first Admin", result);
        var admin = Assert.Single(await Staff(factory));
        Assert.Equal("owner@kavanii.com.au", admin.Email);
        Assert.Equal(StaffRole.Admin, admin.Role);
        Assert.True(admin.MustChangePassword);
        Assert.NotNull(admin.TemporaryPasswordExpiresUtc);
        Assert.False(admin.MfaEnabled);
    }

    [Fact]
    public async Task Once_anyone_exists_the_settings_are_ignored()
    {
        using var factory = new BackOfficeFactory();
        _ = factory.Services;
        await ClearStaff(factory);
        await factory.SeedStaff(StaffRole.Support);

        var result = await FirstAdminBootstrap.RunAsync(factory.Services,
            Config("intruder@example.com", "a-long-temporary-pass-1"));

        Assert.Contains("ignored", result);
        Assert.DoesNotContain(await Staff(factory), s => s.Email == "intruder@example.com");
    }

    [Fact]
    public async Task Missing_or_short_settings_change_nothing()
    {
        using var factory = new BackOfficeFactory();
        _ = factory.Services;
        await ClearStaff(factory);

        Assert.Null(await FirstAdminBootstrap.RunAsync(factory.Services, Config(null, null)));
        Assert.Contains("Set both", await FirstAdminBootstrap.RunAsync(factory.Services, Config("a@b.com", null)));
        Assert.Contains("at least", await FirstAdminBootstrap.RunAsync(factory.Services, Config("a@b.com", "short")));
        Assert.Empty(await Staff(factory));
    }
}
