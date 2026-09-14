using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// What an agent is, as data.
///
/// Agents were C# factory methods: a name, a description and a prompt constant, chosen by a model
/// role written in code. That works for five agents nobody outside the repository needs to change,
/// and it is the wrong shape for a platform somebody else is supposed to adapt. Adding an agent
/// meant editing the product and redeploying it.
///
/// A definition is configuration instead. Adapting the platform to an organisation becomes a
/// settings change rather than a fork.
///
/// What is deliberately NOT here: the tools themselves. A definition names the capabilities it may
/// use, and the runtime binds them to the authenticated caller at the moment of the request. An
/// agent that carried its own tool objects would carry whichever caller's permissions were in
/// scope when it was built, which is exactly the bug the per-request construction exists to avoid.
/// </summary>
public sealed class AgentDefinition
{
    /// <summary>Stable identifier. Referenced by workflows and recorded in run history.</summary>
    [Required, StringLength(64, MinimumLength = 1)]
    public string Name { get; set; } = string.Empty;

    /// <summary>What this agent is for, in one line. Shown to operators, not to the model.</summary>
    [Required, StringLength(256, MinimumLength = 1)]
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// The system prompt.
    ///
    /// Held as text rather than a reference to a constant so a deployment can change an agent's
    /// instructions without a build. The untrusted-content rule is appended by the runtime and is
    /// not the definition's to remove - an agent that could opt out of it would be an agent that
    /// could be talked into anything by a document.
    /// </summary>
    [Required, StringLength(8_000, MinimumLength = 1)]
    public string Instructions { get; set; } = string.Empty;

    /// <summary>
    /// Which model role runs this agent: Chat, Fast, Reasoning or Vision.
    ///
    /// A role rather than a model id, so a deployment swaps models in one place and every agent
    /// follows. Naming a model here would scatter model ids through configuration.
    /// </summary>
    [Required, StringLength(32)]
    public string ModelRole { get; set; } = "Chat";

    /// <summary>
    /// Capabilities this agent may request, by name.
    ///
    /// An allow-list, and empty means no tools at all rather than all of them. That default is the
    /// safe direction: a definition written without thinking about tools gets an agent that can
    /// only talk, not one that can act.
    ///
    /// It can only narrow. The caller's permissions and the workflow's own allow-list still apply,
    /// and nothing here grants access to a capability the caller could not already use.
    /// </summary>
    public IList<string> Capabilities { get; set; } = [];

    /// <summary>
    /// Version of this definition, recorded against runs that used it.
    ///
    /// Without it, a run's history says which agent ran but not which version of it, and an answer
    /// that was correct last month cannot be explained after somebody edits the instructions.
    /// </summary>
    [StringLength(32)]
    public string Version { get; set; } = "v1";
}

/// <summary>
/// The configured agents.
///
/// Definitions supplied here are merged over the built-in ones by name, so a deployment can adjust
/// an agent's instructions or narrow its capabilities without having to restate the rest - and
/// without the platform shipping an empty agent list that every deployment has to fill in before
/// anything works.
/// </summary>
public sealed class AgentOptions
{
    public const string SectionName = "Agents";

    public IList<AgentDefinition> Definitions { get; set; } = [];
}
