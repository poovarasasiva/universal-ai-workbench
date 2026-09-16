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

    /// <summary>
    /// How this agent works: one turn, a tool loop, or plan-and-execute.
    ///
    /// The shape of the run, not a hint. A <c>SingleTurn</c> agent gets one model call and no
    /// chance to act on what comes back; a <c>PlanAndExecute</c> agent decomposes the goal first.
    /// Choosing wrongly is expensive rather than dangerous - plan-and-execute on a question that
    /// needed one lookup spends several model calls to arrive at the same place.
    /// </summary>
    public AgentMode Mode { get; set; } = AgentMode.ToolLoop;

    /// <summary>
    /// What this agent may spend. Null means the deployment's own limits apply unchanged.
    ///
    /// A budget can only tighten. An agent cannot raise a ceiling the platform set, whatever its
    /// definition says - which matters because a definition is configuration, and configuration is
    /// the thing somebody edits when they want a run to go further.
    /// </summary>
    public AgentBudget? Budget { get; set; }

    /// <summary>
    /// Checks to run on the answer before it is returned, by name.
    ///
    /// Deterministic ones run first and decide the outcome. An agent with no evaluators is not
    /// unchecked - the platform's own guardrails still apply - it simply has nothing specific to
    /// prove beyond them.
    /// </summary>
    public IList<string> Evaluators { get; set; } = [];

    /// <summary>
    /// Agents this one may hand work to, by name. Empty means it may not delegate at all.
    ///
    /// An allow-list rather than "any agent", for the same reason capabilities are an allow-list:
    /// delegation is a way to reach tools the delegating agent was not given. An agent restricted
    /// to reading orders, able to delegate to one that can cancel them, is an agent that can cancel
    /// orders through one level of indirection - and the restriction on its own capability list
    /// would look intact while being meaningless.
    ///
    /// Bounded further by depth, so a cycle cannot run away. See DelegationScope.MaxDepth.
    /// </summary>
    public IList<string> SubAgents { get; set; } = [];

    /// <summary>
    /// Whether this agent is offered to external A2A clients.
    ///
    /// Off by default, and an opt-in rather than an opt-out for the same reason capabilities are:
    /// the default must be that a new agent is internal. An agent exposed by accident is one whose
    /// instructions, tools and budget were written for colleagues and are now reachable by whoever
    /// holds a token.
    ///
    /// Exposure changes who may ask, never what the agent may do. An external caller is
    /// authenticated and authorized exactly like an internal one, and the agent's capability
    /// allow-list, budget and approval gates apply unchanged.
    /// </summary>
    public bool ExposeViaA2A { get; set; }
}

/// <summary>
/// How an agent run is shaped.
///
/// Three, and deliberately not more. Each is a genuinely different execution structure rather than a
/// tuning knob, and a fourth would need to earn its place by being something the other three cannot
/// express.
/// </summary>
public enum AgentMode
{
    /// <summary>
    /// One model call, no tools, no loop.
    ///
    /// For agents that reason over what they were handed - a summariser, a classifier, a reviewer.
    /// Cheapest, and the only mode where the answer cannot depend on anything the agent went and
    /// found, which is sometimes exactly the property wanted.
    /// </summary>
    SingleTurn = 0,

    /// <summary>
    /// A model call that may use tools, looping until it answers or hits its budget.
    ///
    /// The default, and right for most work: the model decides what it needs, the platform decides
    /// whether it may have it.
    /// </summary>
    ToolLoop = 1,

    /// <summary>
    /// Decompose the goal into steps, run them, evaluate, replan on failure.
    ///
    /// For goals with genuine structure - several things to establish, some depending on others.
    /// It costs a planning call before any work starts, so it is a poor choice for anything a
    /// single lookup would answer.
    /// </summary>
    PlanAndExecute = 2
}

/// <summary>
/// What an agent run may spend.
///
/// Every value is a ceiling and every one only tightens: the engine takes the smaller of this and
/// the deployment's own limit. That direction is the whole point. Budgets live in configuration, and
/// configuration is what somebody edits when a run keeps stopping short - so a budget that could
/// raise a platform limit would be a platform limit with an override written next to it.
/// </summary>
public sealed class AgentBudget
{
    [Range(1, 100)] public int? MaxSteps { get; set; }

    [Range(1, 200)] public int? MaxToolCalls { get; set; }

    /// <summary>
    /// Total tokens across the run, input and output.
    ///
    /// Checked between steps rather than mid-call, because a model call cannot be stopped halfway
    /// and refunded. A run that crosses the line stops with what it has, which is why the interrupt
    /// carries a partial answer rather than an error.
    /// </summary>
    [Range(1, 10_000_000)] public long? MaxTokens { get; set; }

    [Range(1, 3600)] public int? MaxDurationSeconds { get; set; }

    /// <summary>
    /// What one run of this agent may cost, in the pricing currency.
    ///
    /// Separate from MaxTokens rather than derived from it, because tokens and money stop tracking
    /// each other the moment a run uses more than one model: the same token budget is a different
    /// bill on a large model than on a small one. A deployment that cares about the bill should be
    /// able to say so in the units of the bill.
    ///
    /// Only calls on priced models count towards it. A run entirely on unpriced models can never
    /// exceed a cost budget - which is honest, since nobody has said what it costs - and is still
    /// bounded by the token, step and duration budgets above.
    /// </summary>
    [Range(0.0001, 10_000)] public decimal? MaxCost { get; set; }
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
