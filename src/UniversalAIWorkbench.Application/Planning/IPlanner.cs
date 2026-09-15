using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Planning;

/// <summary>
/// Turns a goal into a plan, and revises one that went wrong.
///
/// An interface because the executor's most important behaviour - what it does when a step fails -
/// cannot otherwise be tested. Proving that a failed step triggers a bounded revision needs a
/// planner whose answers the test chooses, and the real one reaches a model.
///
/// That is the whole justification. There is one production implementation and there is no plan for
/// a second; this exists because a test double needs it, which is the only reason worth adding an
/// abstraction for.
/// </summary>
public interface IPlanner
{
    /// <param name="capabilities">
    /// What the caller can actually do, named so the planner does not propose steps nothing can
    /// carry out. Descriptive only - a step naming a capability the caller lacks is still refused
    /// by the invoker.
    /// </param>
    Task<Result<Plan>> PlanAsync(
        string goal, IReadOnlyList<string> capabilities, CancellationToken cancellationToken);

    /// <summary>
    /// Revises a plan around what failed, keeping what succeeded.
    ///
    /// Replanning from the original goal alone would discard the evidence already gathered and
    /// usually reproduce the same plan - which is how an agent loops rather than recovers.
    /// </summary>
    Task<Result<Plan>> ReplanAsync(
        string goal, Plan failed, IReadOnlyList<string> capabilities, CancellationToken cancellationToken);
}
