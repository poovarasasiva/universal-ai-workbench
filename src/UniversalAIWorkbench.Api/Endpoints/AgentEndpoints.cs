using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Agents;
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
        routes.MapGet("/api/agents", List)
            .WithTags("Agents")
            .WithName("ListAgents")
            .WithSummary("Agents available in this deployment, built in and configured.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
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
