using UniversalAIWorkbench.AI.Evaluation;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Execution;
using UniversalAIWorkbench.Application.Memory;

namespace UniversalAIWorkbench.Api.Setup;

internal static class OptionsSetup
{
    /// <summary>Binds and validates every configuration section. A new options class is registered here.</summary>
    public static void AddWorkbenchOptions(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<WorkflowOptions>()
            .Bind(builder.Configuration.GetSection(WorkflowOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<SecurityOptions>()
            .Bind(builder.Configuration.GetSection(SecurityOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<RagOptions>()
            .Bind(builder.Configuration.GetSection(RagOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<AzureOptions>()
            .Bind(builder.Configuration.GetSection(AzureOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<QuotaOptions>()
            .Bind(builder.Configuration.GetSection(QuotaOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<ConversationOptions>()
            .Bind(builder.Configuration.GetSection(ConversationOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<TraceOptions>()
            .Bind(builder.Configuration.GetSection(TraceOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<ApprovalOptions>()
            .Bind(builder.Configuration.GetSection(ApprovalOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<NotificationOptions>()
            .Bind(builder.Configuration.GetSection(NotificationOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<ModelReasoningOptions>()
            .Bind(builder.Configuration.GetSection(ModelReasoningOptions.SectionName));

        builder.Services.AddOptions<ModelSelectionOptions>()
            .Bind(builder.Configuration.GetSection(ModelSelectionOptions.SectionName));

        // Bound from the root rather than from a "Tenants" section, because the shape is
        // Tenants:{id}:AI:Chat and the dictionary key is the tenant id itself.
        builder.Services.AddOptions<TenantAiOptions>()
            .Bind(builder.Configuration);

        builder.Services.AddOptions<ModelCapabilityOptions>()
            .Bind(builder.Configuration.GetSection(ModelCapabilityOptions.SectionName));
        builder.Services.AddOptions<UniversalAIWorkbench.AI.Evaluation.EvaluationOptions>()
            .Bind(builder.Configuration.GetSection(
                UniversalAIWorkbench.AI.Evaluation.EvaluationOptions.SectionName));
        builder.Services.AddOptions<UniversalAIWorkbench.Application.Memory.MemoryOptions>()
            .Bind(builder.Configuration.GetSection(
                UniversalAIWorkbench.Application.Memory.MemoryOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<CodeExecutionOptions>()
            .Bind(builder.Configuration.GetSection(CodeExecutionOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<MultimodalOptions>()
            .Bind(builder.Configuration.GetSection(MultimodalOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<PlanningOptions>()
            .Bind(builder.Configuration.GetSection(PlanningOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<PricingOptions>()
            .Bind(builder.Configuration.GetSection(PricingOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<UniversalAIWorkbench.Application.Agents.AgentOptions>()
            .Bind(builder.Configuration.GetSection(UniversalAIWorkbench.Application.Agents.AgentOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<ResearchOptions>()
            .Bind(builder.Configuration.GetSection(ResearchOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<FeatureOptions>()
            .Bind(builder.Configuration.GetSection(FeatureOptions.SectionName))
            .ValidateOnStart();
        builder.Services.AddOptions<McpOptions>()
            .Bind(builder.Configuration.GetSection(McpOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<RateLimitOptions>()
            .Bind(builder.Configuration.GetSection(RateLimitOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        builder.Services.AddOptions<FallbackOptions>()
            .Bind(builder.Configuration.GetSection(FallbackOptions.SectionName))
            .ValidateOnStart();
    }
}
