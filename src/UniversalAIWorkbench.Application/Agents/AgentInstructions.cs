namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// Turns a definition's instructions into the text a model actually receives.
///
/// One function, and it exists so there is exactly one answer to "what was this agent told?".
/// Before it, an agent built through <c>WorkbenchAgents</c> had the untrusted-content rule appended
/// by the factory, while a structured call made from a workflow used a prompt constant with the
/// rule already baked into it. Two renderings of the same idea, drifting independently.
///
/// It also matters for provenance. A run records a hash of the rendered instructions so a config
/// edit is visible after the fact, and a hash is only meaningful if everything hashes the same
/// thing that was sent.
/// </summary>
public static class AgentInstructions
{
    /// <summary>
    /// The definition's own instructions plus the untrusted-content rule.
    ///
    /// The rule is appended here rather than written into each definition so a deployment authoring
    /// its own agent cannot leave it out - an agent that could opt out would be an agent a document
    /// could talk into anything.
    /// </summary>
    public static string Render(AgentDefinition definition) =>
        string.Join(
            Environment.NewLine + Environment.NewLine,
            definition.Instructions.Trim(),
            BuiltInAgents.UntrustedContentRule);
}
