using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// Why a run stopped before finishing, when it did.
///
/// Distinct from a failure. Each of these is the platform working correctly: something is needed
/// from a person, or a ceiling was reached. A run that stops for one of these has done real work and
/// usually has a partial answer worth keeping, which is why they are not errors.
/// </summary>
public enum AgentInterrupt
{
    None = 0,

    /// <summary>A high-risk action is waiting on a person.</summary>
    NeedsApproval = 1,

    /// <summary>The agent cannot proceed without something only the requester knows.</summary>
    NeedsClarification = 2,

    /// <summary>
    /// The run reached a budget ceiling.
    ///
    /// Carries whatever was established, because stopping at a limit is not the same as failing:
    /// the work up to that point is still good, and discarding it would make the budget punish the
    /// user for a setting they may not have chosen.
    /// </summary>
    BudgetExhausted = 3
}

/// <summary>What an agent run produced.</summary>
/// <param name="Answer">The answer, or what was established before stopping.</param>
/// <param name="Interrupt">Why it stopped short, if it did.</param>
/// <param name="InterruptDetail">What is needed, for an interrupt a person must act on.</param>
/// <param name="Steps">How many steps ran.</param>
/// <param name="Replans">How many times the plan was revised.</param>
/// <param name="Evidence">What the run established. Kept so an evaluator can check grounding.</param>
public sealed record AgentRunResult(
    string Answer,
    AgentInterrupt Interrupt = AgentInterrupt.None,
    string? InterruptDetail = null,
    int Steps = 0,
    int Replans = 0,
    IReadOnlyList<string>? Evidence = null)
{
    public bool Complete => Interrupt == AgentInterrupt.None;
}

/// <summary>A request to run an agent by name.</summary>
public sealed class AgentRunRequest
{
    /// <summary>The agent to run. Must be one the registry knows.</summary>
    [Required, StringLength(64, MinimumLength = 1)]
    public string Agent { get; set; } = string.Empty;

    /// <summary>What it should achieve.</summary>
    [Required, StringLength(4_000, MinimumLength = 1)]
    public string Goal { get; set; } = string.Empty;
}
