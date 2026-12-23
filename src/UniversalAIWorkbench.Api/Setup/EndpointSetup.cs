using UniversalAIWorkbench.Api.Endpoints;
using UniversalAIWorkbench.Api.HealthChecks;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.Api.Setup;

internal static class EndpointSetup
{
    /// <summary>Every HTTP route. A new endpoint group is one line here.</summary>
    public static void MapWorkbenchEndpoints(this WebApplication app)
    {
        // Liveness answers "is the process running"; it must never touch a dependency.
        app.MapHealthChecks("/health/live", new()
        {
            Predicate = _ => false
        }).AllowAnonymous();

        app.MapHealthChecks("/health/ready", new()
        {
            Predicate = check => check.Tags.Contains("ready"),

            // Names the failing dependency in the body. The status code is unchanged, so the container
            // healthcheck and CI, which read only the code, are unaffected.
            ResponseWriter = HealthReportWriter.WriteAsync
        }).AllowAnonymous();

        // The local token issuer is mapped only in Development, so it is unreachable elsewhere by
        // construction rather than by a flag that could be set wrongly.
        if (app.Environment.IsDevelopment())
        {
            app.MapDevelopmentTokenEndpoints();
            app.MapDevelopmentSeedEndpoints();
        }

        app.MapChatEndpoints();
        app.MapConversationEndpoints();
        app.MapKnowledgeEndpoints();
        app.MapWorkflowEndpoints();
        app.MapApprovalEndpoints();
        app.MapAuditEndpoints();
        app.MapTraceEndpoints();
        app.MapAgentEndpoints();
        app.MapMemoryEndpoints();
        app.MapUsageEndpoints();
        app.MapScheduleEndpoints();
        app.MapA2AEndpoints();
        app.MapEvaluationEndpoints();
        app.MapFeedbackEndpoints();
        app.MapDocumentEndpoints();
        app.MapCapabilityPolicyEndpoints();

        if (app.Configuration.GetValue<bool>($"{FeatureOptions.SectionName}:Mcp"))
        {
            // Streamable HTTP transport. Authentication and tenant binding happen inside the handlers,
            // which route every call through the same capability invoker as the HTTP surface.
            app.MapMcp("/mcp").RequireRateLimiting(RateLimiting.Mcp);
        }

        app.MapHealthChecks("/health", new()
        {
            ResponseWriter = HealthReportWriter.WriteAsync
        }).AllowAnonymous();
    }
}
