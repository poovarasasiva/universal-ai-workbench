using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// The agents this deployment has.
///
/// Read-only, and readable by any authenticated caller. An agent definition is not a secret: it is
/// the platform describing what it can do, in the same spirit as the capabilities endpoint. The
/// instructions are included because an operator adapting the platform needs to see what an agent
/// was told before deciding whether to override it.
///
/// Nothing here can change a definition. Agents are configuration, so they change where
/// configuration changes - not through an API that would let one tenant edit another's platform.
/// </summary>
public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/models", ListModels)
            .WithTags("Models")
            .WithName("ListModels")
            .WithSummary("Models this deployment routes to, and what each is known to support.")
            .RequireRateLimiting(RateLimiting.Api);

        routes.MapGet("/api/agents", List)
            .WithTags("Agents")
            .WithName("ListAgents")
            .WithSummary("Agents available in this deployment, built in and configured.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    /// <summary>
    /// What each role's model is known to be able to do.
    ///
    /// "Known" is doing work in that sentence. A capability can be asserted in configuration,
    /// observed from what a provider actually did, or simply unknown - and the three are reported
    /// distinctly, because "we have not found out" and "it cannot" lead to different decisions.
    /// </summary>
    private static IResult ListModels(
        HttpContext context,
        IModelRouter router,
        IModelCapabilityRegistry capabilities,
        TenantProvider tenantProvider,
        IHostEnvironment environment)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var roles = Enum.GetValues<ModelRole>()
            .Where(router.Supports)
            .Select(role =>
            {
                var modelId = router.ResolveModelId(role);
                var known = capabilities.Describe(modelId);

                return new
                {
                    role = role.ToString(),
                    modelId,
                    toolCalling = known.ToolCalling,
                    structuredOutput = known.StructuredOutput,
                    vision = known.Vision,
                    streaming = known.Streaming,
                    contextTokens = known.ContextTokens
                };
            });

        return TypedResults.Ok(new { models = roles });
    }

    private static IResult List(
        HttpContext context,
        AgentRegistry registry,
        TenantProvider tenantProvider,
        IHostEnvironment environment)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var agents = registry.All().Values
            .OrderBy(agent => agent.Name, StringComparer.OrdinalIgnoreCase)
            .Select(agent => new
            {
                name = agent.Name,
                description = agent.Description,
                modelRole = agent.ModelRole,
                version = agent.Version,
                capabilities = agent.Capabilities,

                // Says whether this agent came from configuration. An operator debugging an
                // unexpected answer needs to know whether they are looking at the platform's
                // wording or their own.
                builtIn = BuiltInAgents.Definitions.ContainsKey(agent.Name)
                    && ReferenceEquals(BuiltInAgents.Definitions[agent.Name], agent),

                instructions = agent.Instructions
            });

        return TypedResults.Ok(new { agents });
    }
}
