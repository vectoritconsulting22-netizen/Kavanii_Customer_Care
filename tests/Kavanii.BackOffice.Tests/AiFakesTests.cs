using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Kavanii.BackOffice.Api.Ai;
using Kavanii.BackOffice.Api.Data;
using Kavanii.BackOffice.Api.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// A fake approved-AI provider: answers from a script (no network, no keys). Records every request so tests can check
/// what would have been sent.
/// </summary>
public sealed class FakeAiProvider(string name, bool australianHosted, bool configured = true) : IAiProvider
{
    public string Name { get; } = name;
    public bool AustralianHosted { get; } = australianHosted;
    public bool IsConfigured { get; } = configured;
    public string Model => "fake-model";
    public string Location => "fake " + Name;

    public ConcurrentQueue<AiProviderRequest> Requests { get; } = new();

    /// <summary>The next turns to give back, in order. When empty, a plain "OK" answer.</summary>
    public ConcurrentQueue<Func<AiProviderRequest, AiProviderTurn>> Script { get; } = new();

    public int TokensPerCall { get; set; } = 10;

    public Task<AiProviderTurn> SendAsync(AiProviderRequest request, CancellationToken ct)
    {
        Requests.Enqueue(request);
        var turn = Script.TryDequeue(out var next) ? next(request) : Text("OK");
        return Task.FromResult(turn);
    }

    public AiProviderTurn Text(string text) =>
        new(true, null, "end_turn", text, [], null, Model, TokensPerCall, TokensPerCall);

    public AiProviderTurn CallTool(string tool, object input) =>
        new(true, null, "tool_use", "", [new AiToolCall("toolu_" + Guid.NewGuid().ToString("N")[..8], tool,
            JsonSerializer.SerializeToElement(input))], "native-blocks", Model, TokensPerCall, TokensPerCall);
}

/// <summary>
/// The real app (BackOfficeFactory's settings and database) with the AI providers swapped for fakes. Staff are seeded
/// and signed in through this host only.
/// </summary>
public sealed class AiHost : IDisposable
{
    public BackOfficeFactory Root { get; } = new();
    public WebApplicationFactory<Program> App { get; }

    public AiHost(Action<Dictionary<string, string?>>? settings = null, params IAiProvider[] providers)
    {
        settings?.Invoke(Root.Settings);
        App = Root.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IAiProvider>();
            foreach (var p in providers) s.AddSingleton(p);
        }));
    }

    public T Get<T>() where T : notnull => App.Services.GetRequiredService<T>();

    public async Task<TResult> WithDb<TResult>(Func<BackOfficeDbContext, Task<TResult>> action)
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>());
    }

    public HttpClient Client()
    {
        var client = App.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false,
        });
        client.DefaultRequestHeaders.Add("X-Requested-With", "backoffice");
        return client;
    }

    public async Task<HttpClient> SignedIn(StaffRole role)
    {
        const string password = "correct-horse-battery-1";
        var secret = Totp.NewSecret();
        var email = $"{role.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}@kavanii.test";
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BackOfficeDbContext>();
            var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<StaffUser>>();
            var protector = scope.ServiceProvider.GetRequiredService<MfaSecretProtector>();
            var user = new StaffUser
            {
                Email = email, Name = $"Test {role}", Role = role, CreatedUtc = DateTime.UtcNow, MfaEnabled = true,
                MfaSecret = protector.Protect(Base32.Encode(secret)),
            };
            user.PasswordHash = hasher.HashPassword(user, password);
            db.StaffUsers.Add(user);
            await db.SaveChangesAsync();
        }
        var client = Client();
        var step = await client.PostAsJsonAsync("/api/auth/sign-in", new { email, password });
        step.EnsureSuccessStatusCode();
        var token = (await step.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaToken").GetString();
        (await client.PostAsJsonAsync("/api/auth/mfa",
            new { mfaToken = token, code = Totp.ComputeAt(secret, DateTimeOffset.UtcNow) })).EnsureSuccessStatusCode();
        return client;
    }

    public void Dispose()
    {
        App.Dispose();
        Root.Dispose();
    }
}
