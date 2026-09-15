using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Planning;

/// <summary>
/// Checks a plan before anything acts on it.
///
/// A plan comes from a model, which makes it untrusted input in exactly the way a tool call is.
/// Schema validation proves it is shaped like a plan; it does not prove the plan is executable. A
/// step that depends on itself, two steps in a cycle, or a dependency on an id that was never
/// defined all deserialise perfectly and then hang the executor - which is the worst failure mode
/// available, because nothing errors and nothing finishes.
///
/// Rejecting is better than repairing. Silently dropping a bad dependency would execute a plan the
/// model did not propose, and the run would be explained by a plan that is not the one that ran.
/// </summary>
public static class PlanValidator
{
    public static Result<Plan> Validate(Plan plan, int maxSteps)
    {
        if (plan.Steps.Count == 0)
        {
            return Error.Validation("plan.empty", "The plan has no steps.");
        }

        if (plan.Steps.Count > maxSteps)
        {
            return Error.Validation(
                "plan.too_long",
                $"The plan has {plan.Steps.Count} steps and the limit is {maxSteps}.");
        }

        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var step in plan.Steps)
        {
            if (string.IsNullOrWhiteSpace(step.Id))
            {
                return Error.Validation("plan.step_unnamed", "A step has no id.");
            }

            if (!ids.Add(step.Id))
            {
                // Two steps answering to one id makes a dependency ambiguous, and the executor
                // would resolve it by whichever happened to be first in the list.
                return Error.Validation(
                    "plan.duplicate_step", $"Two steps share the id '{step.Id}'.");
            }
        }

        foreach (var step in plan.Steps)
        {
            foreach (var dependency in step.DependsOn)
            {
                if (string.Equals(dependency, step.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return Error.Validation(
                        "plan.self_dependency", $"Step '{step.Id}' depends on itself.");
                }

                if (!ids.Contains(dependency))
                {
                    return Error.Validation(
                        "plan.unknown_dependency",
                        $"Step '{step.Id}' depends on '{dependency}', which is not in the plan.");
                }
            }
        }

        return HasCycle(plan, out var cycle)
            ? Error.Validation("plan.cycle", $"The plan has a circular dependency: {cycle}.")
            : Result<Plan>.Success(plan);
    }

    /// <summary>
    /// Depth-first search with a recursion stack.
    ///
    /// Returns the cycle rather than merely reporting one, because "there is a cycle somewhere in
    /// your six-step plan" is not actionable and this failure is one a prompt change usually fixes.
    /// </summary>
    private static bool HasCycle(Plan plan, out string cycle)
    {
        var byId = plan.Steps.ToDictionary(step => step.Id, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var path = new List<string>();

        foreach (var step in plan.Steps)
        {
            if (Visit(step.Id, byId, visited, stack, path))
            {
                cycle = string.Join(" -> ", path);
                return true;
            }
        }

        cycle = string.Empty;
        return false;
    }

    private static bool Visit(
        string id,
        IReadOnlyDictionary<string, PlanStep> byId,
        HashSet<string> visited,
        HashSet<string> stack,
        List<string> path)
    {
        if (stack.Contains(id))
        {
            path.Add(id);
            return true;
        }

        if (!visited.Add(id))
        {
            return false;
        }

        stack.Add(id);
        path.Add(id);

        if (byId.TryGetValue(id, out var step))
        {
            foreach (var dependency in step.DependsOn)
            {
                if (Visit(dependency, byId, visited, stack, path))
                {
                    return true;
                }
            }
        }

        stack.Remove(id);
        path.RemoveAt(path.Count - 1);
        return false;
    }
}
