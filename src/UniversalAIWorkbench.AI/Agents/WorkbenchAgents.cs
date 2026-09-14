using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Prompts;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Agents;

/// <summary>
/// Builds the small set of reusable agents the workflows compose.
///
/// There are five, and deliberately not more. Agents multiply cost and latency - every one is at
/// least one model round trip - and a fine-grained swarm mostly produces handoff overhead and more
/// places for an instruction to be misread. These five exist because each owns a genuinely
/// different job: find evidence, fetch data, reason over it, check the reasoning, decide what next.
///
/// There is no ResponseAgent. Composing a final answer from an already-structured analysis is
/// deterministic formatting, and spending a model call on it would add a step whose only power is
/// to introduce claims the analysis did not contain.
///
/// Agents are created per request rather than cached, because each one is bound to the tool set of
/// the authenticated caller. A cached agent would carry another caller permissions.
/// </summary>
public sealed class WorkbenchAgents
{
    private readonly IModelRouter _router;
    private readonly ILoggerFactory _loggerFactory;

    public WorkbenchAgents(IModelRouter router, ILoggerFactory loggerFactory)
    {
        _router = router;
        _loggerFactory = loggerFactory;
    }

    /// <summary>
    /// Builds an agent from a definition.
    ///
    /// The tools passed in are the caller's, already bound and already gated. This narrows them to
    /// the definition's allow-list and can only subtract: an agent cannot be given a capability the
    /// caller could not already use, whatever its definition says.
    ///
    /// The untrusted-content rule is appended here rather than written into each definition, so a
    /// deployment writing its own agent cannot forget it.
    /// </summary>
    public Result<AIAgent> CreateFrom(AgentDefinition definition, IList<AITool> callerTools)
    {
        if (!Enum.TryParse<ModelRole>(definition.ModelRole, ignoreCase: true, out var role))
        {
            return Result<AIAgent>.Failure(Error.Validation(
                "agent.unknown_model_role",
                $"Agent '{definition.Name}' names model role '{definition.ModelRole}', which does not exist."));
        }

        if (!_router.Supports(role))
        {
            return Result<AIAgent>.Failure(Error.Validation(
                "agent.role_unavailable",
                $"Agent '{definition.Name}' needs the '{role}' role, which this provider profile has no model for."));
        }

        var allowed = definition.Capabilities.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // An empty allow-list means no tools, not every tool. A definition written without
        // thinking about capabilities gets an agent that can only talk.
        var tools = allowed.Count == 0
            ? []
            : callerTools.Where(tool => allowed.Contains(tool.Name)).ToList();

        var instructions = string.Join(
            Environment.NewLine + Environment.NewLine,
            definition.Instructions,
            BuiltInAgents.UntrustedContentRule);

        return Result<AIAgent>.Success(
            Create(definition.Name, definition.Description, instructions, role, tools));
    }

    /// <summary>Queries approved business data through capability tools only.</summary>
    public AIAgent CreateDataAgent(IList<AITool> tools) =>
        Create("DataAgent",
            "Retrieves and summarises business data using approved data tools.",
            AgentPrompts.Data, ModelRole.Chat, tools);

    /// <summary>
    /// Model client for the analysis step. Reasons over already-collected evidence, so it needs no
    /// tools, no session and no turn loop - just one call whose output must conform to a schema.
    /// Wrapping that in agent machinery would add a layer that does nothing.
    ///
    /// Uses the reasoning role: this is the step where model quality actually changes the answer.
    /// </summary>
    public IChatClient AnalysisClient() => _router.GetClient(ModelRole.Reasoning);

    /// <summary>
    /// Model client for the validation step.
    ///
    /// It gets no tools deliberately. Its job is to judge the evidence it was handed, and the
    /// ability to go and fetch more would let it rescue a conclusion that the collected evidence
    /// did not support - turning the reviewer into a second author.
    /// </summary>
    public IChatClient ValidationClient() => _router.GetClient(ModelRole.Reasoning);

    private AIAgent Create(
        string name, string description, string instructions, ModelRole role, IList<AITool>? tools) =>
        new ChatClientAgent(
            _router.GetClient(role),
            instructions: instructions,
            name: name,
            description: description,
            tools: tools,
            loggerFactory: _loggerFactory);
}
