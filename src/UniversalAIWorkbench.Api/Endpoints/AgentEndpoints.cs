using System.Text.Json;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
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

        routes.MapPost("/api/agents/{name}/runs", StartRun)
            .WithTags("Agents")
            .WithName("StartAgentRun")
            .WithSummary("Runs a configured agent against a goal.")
            // The workflow limiter, not the API one. An agent run provokes the same work a workflow
            // does - several model calls and tool invocations - and limiting it as though it were a
            // cheap read would let the expensive path in through the cheap door.
            .RequireRateLimiting(RateLimiting.Workflows);

        return routes;
    }

    /// <summary>
    /// Starts a run of a named agent.
    ///
    /// It goes through the workflow engine rather than calling the runtime directly, which is the
    /// whole design in one line: an agent run is a workflow run, so it is authorized, bounded,
    /// persisted, journalled, checkpointed and audited by exactly the code that does those things
    /// for everything else. A direct path would be a second way to make a model act, and the
    /// platform's most important property is that there is only one.
    ///
    /// Accepted rather than awaited. An agent run takes as long as it takes, and the caller follows
    /// it on the run stream like any other.
    /// </summary>
    private static async Task<IResult> StartRun(
        string name,
        AgentRunRequest request,
        HttpContext context,
        AgentRegistry agents,
        IWorkflowStateStore stateStore,
        IBackgroundWorkflowRunner runner,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        // Resolved before anything is persisted, so a misspelled agent is a 404 naming the ones
        // that exist rather than a run row that exists only to fail.
        var definition = agents.Resolve(name);

        if (!definition.IsSuccess)
        {
            return definition.Error!.ToProblem(context);
        }

        if (string.IsNullOrWhiteSpace(request.Goal))
        {
            return Error.Validation("agent.no_goal", "An agent run needs a goal.").ToProblem(context);
        }

        var input = JsonSerializer.Serialize(
            new AgentRunRequest { Agent = definition.Value.Name, Goal = request.Goal },
            RunStateJson.Options);

        var executionId = await stateStore.CreateAsync(
            caller.TenantId,
            "agent",
            caller.CorrelationId,
            caller.UserId,
            input,
            cancellationToken,
            caller.Roles);

        // The row is the queue. Notify wakes a worker rather than handing it the id, so a run
        // survives this process going away between the insert and the pickup.
        runner.Notify();

        return TypedResults.Accepted($"/api/workflows/{executionId}", new
        {
            workflowId = executionId,
            agent = definition.Value.Name,
            mode = definition.Value.Mode.ToString(),
            correlationId = caller.CorrelationId
        });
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

                // How the run is shaped, what it may spend, and what its answer must pass. All
                // three change what a run does, so leaving them out made the endpoint that lists
                // agents unable to explain why two of them behave differently.
                mode = agent.Mode.ToString(),
                evaluators = agent.Evaluators,
                budget = agent.Budget is null ? null : new
                {
                    agent.Budget.MaxSteps,
                    agent.Budget.MaxToolCalls,
                    agent.Budget.MaxTokens,
                    agent.Budget.MaxDurationSeconds
                },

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
