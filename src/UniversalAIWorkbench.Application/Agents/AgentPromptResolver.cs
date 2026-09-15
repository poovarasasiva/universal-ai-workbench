using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// Resolves an agent's rendered instructions, recording what it resolved.
///
/// The structured single-shot calls - analysis, validation, and the three research steps - are not
/// agents with tools, so they never touch the agent factory. Before this they each reached for a
/// prompt constant, which meant the platform had two answers to "what was this step told" and only
/// one of them was covered by a run's provenance hash.
///
/// Going through here makes the recording automatic. A workflow cannot use a prompt without the run
/// noticing, which is the only version of this that stays true - a workflow asked to remember to
/// report its own provenance eventually forgets, and a half-recorded run reads as a complete one.
/// </summary>
public sealed class AgentPromptResolver
{
    private readonly AgentRegistry _registry;

    public AgentPromptResolver(AgentRegistry registry) => _registry = registry;

    /// <summary>
    /// The rendered instructions for a built-in or configured agent.
    ///
    /// Returns a failure rather than an empty string when the definition is missing. A model handed
    /// an empty system prompt still answers, and nobody reading that answer could tell it had been
    /// produced with no rules at all.
    /// </summary>
    public Result<string> Render(string agentName)
    {
        var definition = _registry.Resolve(agentName);

        if (!definition.IsSuccess)
        {
            return Result<string>.Failure(definition.Error!);
        }

        var rendered = AgentInstructions.Render(definition.Value);

        // Null outside a run, which is correct: a chat request has no run row to record against.
        AmbientRunProvenance.Current?.RecordAgent(definition.Value, rendered);

        return Result<string>.Success(rendered);
    }

    /// <summary>
    /// The rendered instructions, or a thrown exception.
    ///
    /// For the call sites that are inside a structured-output expression, where a Result has
    /// nowhere to go. A missing definition is a deployment fault, not a runtime condition: the
    /// configuration names an agent that does not exist, and the run should stop saying so rather
    /// than continue ungoverned.
    /// </summary>
    public string RenderOrThrow(string agentName)
    {
        var rendered = Render(agentName);

        if (!rendered.IsSuccess)
        {
            throw new InvalidOperationException(
                $"The '{agentName}' agent definition could not be resolved: {rendered.Error!.Message}");
        }

        return rendered.Value;
    }
}
