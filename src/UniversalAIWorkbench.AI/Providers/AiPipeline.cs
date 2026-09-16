using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.AI.Middleware;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>
/// Shared delegating-client pipeline applied to every provider client.
/// Building it here - rather than per provider - is what keeps cross-cutting behaviour
/// (telemetry, token accounting, tool invocation) identical when the provider changes.
/// </summary>
internal static class AiPipeline
{
    /// <summary>OpenTelemetry source name for all AI spans emitted by this application.</summary>
    public const string ActivitySourceName = "UniversalAIWorkbench.AI";

    public static IChatClient Build(IChatClient inner, IServiceProvider services)
    {
        var loggerFactory = services.GetRequiredService<Microsoft.Extensions.Logging.ILoggerFactory>();
        var tokenUsage = services.GetRequiredService<TokenUsageTracker>();

        // The deployment-wide agent-turn ceiling. One "turn" is one model round trip inside a
        // tool-calling conversation, which is exactly what this bounds. Applied here rather than
        // per workflow because the client is cached per model: a workflow may still tighten its
        // own step and tool budgets, which the engine owns.
        var maxAgentTurns = services.GetRequiredService<IOptions<WorkflowOptions>>().Value.MaxAgentTurns;

        return new ChatClientBuilder(inner)
            .UseLogging(loggerFactory)
            .UseOpenTelemetry(loggerFactory, ActivitySourceName)
            // Records prompt/completion tokens where the provider reports them. Local providers
            // may omit usage entirely, which the tracker treats as "unknown", not zero.
            .Use(next => new TokenUsageChatClient(
                next,
                tokenUsage,
                services.GetRequiredService<IOptionsMonitor<PricingOptions>>()))
            // Above function invocation, so one budget check covers a whole tool-calling
            // conversation rather than each round trip inside it re-checking - and so a tenant
            // that runs out mid-conversation stops rather than finishing the loop it started.
            .Use(next => new TokenQuotaChatClient(
                next,
                services.GetRequiredService<IServiceScopeFactory>(),
                services.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TokenQuotaChatClient>>()))
            // Function invocation is added last so tool calls flow through the layers above.
            .UseFunctionInvocation(loggerFactory, client =>
                client.MaximumIterationsPerRequest = maxAgentTurns)
            .Build(services);
    }
}
