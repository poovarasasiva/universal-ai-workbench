using FluentAssertions;
using UniversalAIWorkbench.Application.Planning;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Planning;

/// <summary>
/// Plan semantics.
///
/// A plan comes from a model, which makes it untrusted input in exactly the way a tool call is.
/// Schema validation proves it is shaped like a plan; these prove it is one that can actually be
/// executed - because a self-dependency or a cycle deserialises perfectly and then hangs the
/// executor, which is the worst failure available: nothing errors and nothing finishes.
/// </summary>
public class PlanValidatorTests
{
    [Fact]
    public void AcceptsAStraightforwardPlan()
    {
        var plan = Plan(("a", []), ("b", ["a"]), ("c", ["b"]));

        PlanValidator.Validate(plan, maxSteps: 6).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void RejectsAnEmptyPlan()
    {
        // A plan with no steps is not a plan, and executing it would report success having done
        // nothing.
        var result = PlanValidator.Validate(new Plan { Objective = "x" }, maxSteps: 6);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("plan.empty");
    }

    [Fact]
    public void RejectsAPlanLongerThanTheLimit()
    {
        var plan = Plan(("a", []), ("b", []), ("c", []));

        var result = PlanValidator.Validate(plan, maxSteps: 2);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("plan.too_long");
    }

    [Fact]
    public void RejectsASelfDependency()
    {
        // The executor would wait for a step to finish before starting it.
        var result = PlanValidator.Validate(Plan(("a", ["a"])), maxSteps: 6);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("plan.self_dependency");
    }

    [Fact]
    public void RejectsACycle()
    {
        var result = PlanValidator.Validate(Plan(("a", ["c"]), ("b", ["a"]), ("c", ["b"])), maxSteps: 6);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("plan.cycle");

        // Names the cycle. "There is a circular dependency somewhere in your six-step plan" is not
        // something anyone can act on.
        result.Error.Message.Should().Contain("->");
    }

    [Fact]
    public void RejectsADependencyOnAStepThatDoesNotExist()
    {
        // A model naming a step it did not produce. Silently dropping the dependency would execute
        // a plan nobody proposed, and the run would be explained by a plan that is not the one
        // that ran.
        var result = PlanValidator.Validate(Plan(("a", ["ghost"])), maxSteps: 6);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("plan.unknown_dependency");
    }

    [Fact]
    public void RejectsDuplicateStepIds()
    {
        // Two steps answering to one id makes every dependency on it ambiguous, and the executor
        // would resolve it by list order.
        var plan = Plan(("a", []), ("a", []));

        var result = PlanValidator.Validate(plan, maxSteps: 6);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("plan.duplicate_step");
    }

    internal static Plan Plan(params (string Id, string[] DependsOn)[] steps) => new()
    {
        Objective = "Do the thing",
        Steps = steps.Select(step => new PlanStep
        {
            Id = step.Id,
            Description = $"Step {step.Id}",
            DependsOn = step.DependsOn.ToList()
        }).ToList()
    };
}

/// <summary>
/// How a plan advances, and how it stops.
///
/// The dangerous states are the ones where nothing is runnable and nothing is finished - an
/// executor in that state spins rather than failing.
/// </summary>
public class PlanProgressTests
{
    [Fact]
    public void OnlyStepsWithSatisfiedDependenciesAreReady()
    {
        var plan = PlanValidatorTests.Plan(("a", []), ("b", ["a"]));

        plan.Ready().Select(step => step.Id).Should().Equal("a");

        Step(plan, "a").Status = PlanStepStatus.Succeeded;

        plan.Ready().Select(step => step.Id).Should().Equal("b");
    }

    [Fact]
    public void IndependentStepsAreReadyTogether()
    {
        // The reason a plan is a graph rather than a list. Two lookups that need nothing from each
        // other should not be serialised because the model happened to write one of them second.
        var plan = PlanValidatorTests.Plan(("a", []), ("b", []), ("c", ["a", "b"]));

        plan.Ready().Select(step => step.Id).Should().BeEquivalentTo("a", "b");
    }

    [Fact]
    public void AStepWaitsForAllOfItsDependencies()
    {
        var plan = PlanValidatorTests.Plan(("a", []), ("b", []), ("c", ["a", "b"]));

        Step(plan, "a").Status = PlanStepStatus.Succeeded;

        plan.Ready().Select(step => step.Id).Should().Equal("b");
    }

    [Fact]
    public void AFailedStepSkipsEverythingBehindIt()
    {
        // Rather than leaving them pending for ever. A plan where nothing is runnable and nothing
        // is finished is one the executor cannot advance and cannot end.
        var plan = PlanValidatorTests.Plan(("a", []), ("b", ["a"]), ("c", ["b"]));

        Step(plan, "a").Status = PlanStepStatus.Failed;
        plan.SkipUnreachable();

        Step(plan, "b").Status.Should().Be(PlanStepStatus.Skipped);
        Step(plan, "c").Status.Should().Be(PlanStepStatus.Skipped);
        plan.IsComplete().Should().BeTrue();
    }

    [Fact]
    public void AFailureDoesNotSkipAnIndependentBranch()
    {
        // The decisive case for a graph. One branch failing must not abandon work that never
        // depended on it - otherwise a partial answer becomes no answer.
        var plan = PlanValidatorTests.Plan(("a", []), ("b", ["a"]), ("x", []));

        Step(plan, "a").Status = PlanStepStatus.Failed;
        plan.SkipUnreachable();

        Step(plan, "b").Status.Should().Be(PlanStepStatus.Skipped);
        Step(plan, "x").Status.Should().Be(PlanStepStatus.Pending);
        plan.IsComplete().Should().BeFalse();
    }

    [Fact]
    public void APlanIsCompleteOnlyWhenNothingIsPendingOrRunning()
    {
        var plan = PlanValidatorTests.Plan(("a", []), ("b", []));

        plan.IsComplete().Should().BeFalse();

        Step(plan, "a").Status = PlanStepStatus.Succeeded;
        plan.IsComplete().Should().BeFalse();

        Step(plan, "b").Status = PlanStepStatus.Failed;
        plan.IsComplete().Should().BeTrue();
    }

    [Fact]
    public void ARunningStepIsNotReadyAgain()
    {
        // Otherwise a step in flight would be picked up a second time by the next batch, and a
        // capability with an effect would run twice.
        var plan = PlanValidatorTests.Plan(("a", []));

        Step(plan, "a").Status = PlanStepStatus.Running;

        plan.Ready().Should().BeEmpty();
    }

    private static PlanStep Step(Plan plan, string id) =>
        plan.Steps.First(step => step.Id == id);
}
