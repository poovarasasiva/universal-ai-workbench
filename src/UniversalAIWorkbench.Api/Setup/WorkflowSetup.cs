using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.AI.Evaluation;
using UniversalAIWorkbench.AI.Tools;
using UniversalAIWorkbench.AI.Workflows;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Api.Infrastructure;

namespace UniversalAIWorkbench.Api.Setup;

internal static class WorkflowSetup
{
    /// <summary>Every workflow the platform can run. A new workflow is one line here.</summary>
    public static void AddWorkbenchWorkflows(this WebApplicationBuilder builder)
    {
        // Scoped, not singleton: it routes through IntentCatalog, which reads the scoped workflow
        // registry. A singleton router would capture one request's registry and keep it for the process.
        builder.Services.AddScoped<IntentRouter>();
        builder.Services.AddScoped<UniversalAIWorkbench.Application.Workflows.IntentCatalog>();
        builder.Services.AddScoped<CapabilityToolProvider, WorkflowCapabilityToolProvider>();
        builder.Services.AddScoped<WorkflowEngine>();
        builder.Services.AddScoped<WorkflowRegistry>();
        builder.Services.AddScoped<IWorkflow, GeneralAssistantWorkflow>();
        builder.Services.AddScoped<IWorkflow, KnowledgeRagWorkflow>();
        builder.Services.AddScoped<IWorkflow, OrderStatusWorkflow>();
        builder.Services.AddScoped<IWorkflow, IncidentInvestigationWorkflow>();
        builder.Services.AddScoped<IWorkflow, OrderActionWorkflow>();
        builder.Services.AddScoped<IWorkflow, DeepResearchWorkflow>();
        builder.Services.AddScoped<IWorkflow, GoalWorkflow>();

        // One workflow that runs any configured agent, which is what makes "define an agent in
        // configuration and run it" true rather than aspirational.
        builder.Services.AddScoped<IWorkflow, AgentRunWorkflow>();
        builder.Services.AddScoped<AgentRuntime>();
        builder.Services.AddScoped<UniversalAIWorkbench.AI.Evaluation.EvalRunner>();

        // Deterministic checks, available to any agent that names them. Registered as a set so a module
        // can contribute its own without this list being edited.
        builder.Services.AddSingleton<IAgentEvaluator, NonEmptyAnswerEvaluator>();
        builder.Services.AddSingleton<IAgentEvaluator, GroundedAnswerEvaluator>();
    }

    /// <summary>Hosted services: the background runner and the housekeeping jobs.</summary>
    public static void AddWorkbenchBackgroundServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddSingleton<BackgroundWorkflowRunner>();
        builder.Services.AddSingleton<IBackgroundWorkflowRunner>(sp => sp.GetRequiredService<BackgroundWorkflowRunner>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<BackgroundWorkflowRunner>());

        // Closes out runs abandoned by a restart. Only ones past their own timeout, so a second instance
        // cannot mark a first instance's live runs as failed when it boots.
        builder.Services.AddHostedService<StaleWorkflowReconciler>();

        // Acts on approvals nobody answered. Without it an expired approval left its run waiting for a
        // person who was never coming, indistinguishable in the queue from one still being considered.
        builder.Services.AddHostedService<ApprovalTimeoutService>();

        // Starts scheduled work by writing to the same queue a person would, so a scheduled run carries
        // the same tenancy, budgets and audit trail as one somebody asked for.
        builder.Services.AddHostedService<ScheduleService>();

        // Runs whether or not tracing is on, so that switching it off clears what was already collected
        // rather than leaving it until somebody switches it back on.
        builder.Services.AddHostedService<TraceRetentionService>();
    }
}
