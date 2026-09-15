using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.AI.Structured;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Planning;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Planning;

/// <summary>
/// Turns a goal into a plan, and revises one when a step fails.
///
/// Planning was embedded in a single workflow: deep research generated search queries and called
/// that a plan. That works for deep research and generalises to nothing, so every other multi-step
/// job was a hand-written sequence with the order baked into C#.
///
/// This is the reusable piece. It produces a dependency graph of intents - not tool calls. A
/// planner that emitted capability names would be deciding HOW as well as WHAT, and the shape of
/// this platform is that the model decides what it needs while code decides whether and how it
/// happens. A step says "find the orders still open"; the agent executing it chooses the capability,
/// and the invoker still gates it.
/// </summary>
public sealed class Planner : IPlanner
{
    private readonly StructuredOutputService _structured;
    private readonly IModelRouter _router;
    private readonly IOptionsMonitor<PlanningOptions> _options;
    private readonly ILogger<Planner> _logger;

    public Planner(
        StructuredOutputService structured,
        IModelRouter router,
        IOptionsMonitor<PlanningOptions> options,
        ILogger<Planner> logger)
    {
        _structured = structured;
        _router = router;
        _options = options;
        _logger = logger;
    }

    /// <param name="capabilities">
    /// What the caller can actually do, named so the planner does not propose steps nothing can
    /// carry out. Descriptive only - it never becomes a tool call from here, and a step naming a
    /// capability the caller lacks would still be refused by the invoker.
    /// </param>
    public async Task<Result<Plan>> PlanAsync(
        string goal,
        IReadOnlyList<string> capabilities,
        CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        var prompt = $"""
            You break a goal into a short plan.

            Rules:
            - At most {options.MaxSteps} steps. Fewer is better.
            - Each step states what must be established or done, not which tool to use.
            - Give each step a short id. Use DependsOn only where a step genuinely needs an
              earlier step's result - steps that do not depend on each other will run at the
              same time.
            - Do not invent work. If the goal needs one step, produce one step.

            The system can do these things, for context only. Do not name them in a step:
            {string.Join(", ", capabilities)}
            """;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, prompt),
            new(ChatRole.User, goal)
        };

        // The reasoning model: decomposition is the step where model quality changes the answer,
        // and a bad plan costs every step that follows it.
        var generated = await _structured
            .GenerateAsync<Plan>(_router.GetClient(ModelRole.Reasoning), messages, cancellationToken)
            .ConfigureAwait(false);

        if (!generated.IsSuccess)
        {
            return Result<Plan>.Failure(generated.Error!);
        }

        // Shaped like a plan is not the same as executable. A self-dependency or a cycle
        // deserialises perfectly and then hangs the executor, which is the worst failure available
        // because nothing errors and nothing finishes.
        var validated = PlanValidator.Validate(generated.Value, options.MaxSteps);

        if (!validated.IsSuccess)
        {
            _logger.LogWarning(
                "The planner produced an unusable plan: {Code}.", validated.Error!.Code);
        }

        return validated;
    }

    /// <summary>
    /// Revises a plan around a step that failed.
    ///
    /// The failed step and its error are given to the model, along with what did work. Replanning
    /// from the original goal alone would discard the evidence already gathered and usually
    /// reproduce the same plan - which is how an agent loops rather than recovers.
    /// </summary>
    public async Task<Result<Plan>> ReplanAsync(
        string goal,
        Plan failed,
        IReadOnlyList<string> capabilities,
        CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        var completed = failed.Steps
            .Where(step => step.Status == PlanStepStatus.Succeeded)
            .Select(step => $"- {step.Description}: {Trim(step.Result)}")
            .ToList();

        var problems = failed.Steps
            .Where(step => step.Status == PlanStepStatus.Failed)
            .Select(step => $"- {step.Description}: {Trim(step.Error)}")
            .ToList();

        var prompt = $"""
            A plan partly failed. Produce a revised plan for what remains.

            Rules:
            - At most {options.MaxSteps} steps.
            - Do not repeat work that already succeeded; it is listed below and its results stand.
            - Do not simply retry a step that failed in the same way. Either approach it
              differently or leave it out and say what the answer will be missing.
            - If nothing useful remains to try, return a single step that reports what is known.

            Already established:
            {(completed.Count > 0 ? string.Join("\n", completed) : "- nothing")}

            What failed:
            {(problems.Count > 0 ? string.Join("\n", problems) : "- nothing")}
            """;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, prompt),
            new(ChatRole.User, goal)
        };

        var generated = await _structured
            .GenerateAsync<Plan>(_router.GetClient(ModelRole.Reasoning), messages, cancellationToken)
            .ConfigureAwait(false);

        return generated.IsSuccess
            ? PlanValidator.Validate(generated.Value, options.MaxSteps)
            : Result<Plan>.Failure(generated.Error!);
    }

    /// <summary>Keeps a step summary short enough that several fit in the replanning prompt.</summary>
    private static string Trim(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "(no detail)"
        : value.Length <= 300 ? value
        : value[..300] + "…";
}
