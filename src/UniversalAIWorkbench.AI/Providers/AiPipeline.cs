using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.AI.Middleware;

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

        return new ChatClientBuilder(inner)
            .UseLogging(loggerFactory)
            .UseOpenTelemetry(loggerFactory, ActivitySourceName)
            // Records prompt/completion tokens where the provider reports them. Local providers
            // may omit usage entirely, which the tracker treats as "unknown", not zero.
            .Use(next => new TokenUsageChatClient(next, tokenUsage))
            // Function invocation is added last so tool calls flow through the layers above.
            .UseFunctionInvocation(loggerFactory)
            .Build(services);
    }
}
