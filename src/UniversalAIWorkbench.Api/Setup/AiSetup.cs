using UniversalAIWorkbench.AI;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.AI.Chat;
using UniversalAIWorkbench.AI.Rag;
using UniversalAIWorkbench.AI.Structured;
using UniversalAIWorkbench.AI.Tools;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Guardrails;

namespace UniversalAIWorkbench.Api.Setup;

internal static class AiSetup
{
    /// <summary>Model clients, guardrails and the chat-facing services.</summary>
    public static void AddWorkbenchChatServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddWorkbenchAi(builder.Configuration);
        builder.Services.AddSingleton<InputGuardrail>();
        builder.Services.AddSingleton<AttachmentGuardrail>();
        builder.Services.AddSingleton<ChatService>();
        builder.Services.AddScoped<CapabilityToolFactory>();
        builder.Services.AddScoped<GroundedAnswerService>();
        builder.Services.AddSingleton<StructuredOutputService>();
        builder.Services.AddSingleton<WorkbenchAgents>();
    }
}
