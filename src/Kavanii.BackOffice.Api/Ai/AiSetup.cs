using Kavanii.BackOffice.Api.Knowledge;
using Kavanii.BackOffice.Api.Support;

namespace Kavanii.BackOffice.Api.Ai;

/// <summary>
/// Service registration for the AI platform. With no provider settings everything answers "not connected" and nothing
/// leaves the server; the support features below then behave exactly as their rule-based versions.
/// </summary>
public static class AiSetup
{
    public static IServiceCollection AddBackOfficeAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<AiOptions>();
        services.AddSingleton<AiUsageLog>();
        services.AddSingleton<IAiProvider>(sp => ClaudeProvider.ForAnthropic(sp.GetRequiredService<AiOptions>(),
            logger: sp.GetRequiredService<ILoggerFactory>().CreateLogger<ClaudeProvider>()));
        services.AddSingleton<IAiProvider>(sp => ClaudeProvider.ForBedrock(sp.GetRequiredService<AiOptions>(),
            logger: sp.GetRequiredService<ILoggerFactory>().CreateLogger<ClaudeProvider>()));
        // OpenAI powers the Growth features (Ai:Growth:Provider); registered last so it's never the "no preference" pick
        // ahead of an Australian-hosted provider. The concrete type is shared with the Growth image generator.
        services.AddSingleton(sp => new OpenAiProvider(sp.GetRequiredService<AiOptions>(),
            logger: sp.GetRequiredService<ILoggerFactory>().CreateLogger<OpenAiProvider>()));
        services.AddSingleton<IAiProvider>(sp => sp.GetRequiredService<OpenAiProvider>());
        services.AddSingleton<AiRouter>();
        services.AddSingleton<IAiClient>(sp => sp.GetRequiredService<AiRouter>());
        services.AddSingleton<IAiToolClient>(sp => sp.GetRequiredService<AiRouter>());
        services.AddSingleton<IAiFeatures>(sp => sp.GetRequiredService<AiRouter>());

        // Claude-backed support features behind Ai:Features:triage / knowledge-draft / chat-agent / ticket-answer. Each falls back to the
        // rule-based version when AI isn't available or fails. Registered after Program.cs's TemplateKnowledgeDrafter,
        // so these win when resolved.
        services.AddSingleton<IKnowledgeDrafter, ClaudeKnowledgeDrafter>();
        services.AddSingleton<ITicketTriage, ClaudeTicketTriage>();
        services.AddScoped<IChatAgent, ClaudeChatAgent>();
        services.AddScoped<ITicketResponder, ClaudeTicketResponder>();
        return services;
    }
}
