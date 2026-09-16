using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.AI.Planning;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Planning;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Planning;

/// <summary>
/// What the executor does when a step fails.
///
/// The behaviour is hard to provoke live and easy to get wrong, which is exactly the combination a
/// scripted test is for. A live attempt using a non-existent order did not replan at all - and it
/// was right not to: the lookup returned not-found, the agent reported that, and the step
/// *succeeded*. A not-found is an answer. Replanning on it would send the agent hunting for a
/// different record until it found one it liked.
///
/// So a replan needs a step that genuinely failed, which is what these arrange.
/// </summary>
public class PlanExecutorReplanTests
{
    [Fact]
    public async Task AFailedStepTriggersARevision()
    {
        var planner = new ScriptedPlanner(
            first: Plan("a", "Look up the thing"),
            revised: Plan("b", "Look up the thing a different way"));

        var executor = Executor(planner);

        // Fails the first step, succeeds anything after it - so the run recovers only if it
        // actually replans.
        var attempts = 0;

        var result = await executor.ExecuteAsync(
            "find the thing",
            ["get_order_status"],
            new FakeContext(),
            (step, inputs, token) =>
            {
                attempts++;

                return Task.FromResult(step.Id == "a"
                    ? Error.Dependency("step.failed", "the tool returned an error")
                    : Result<string>.Success("found it"));
            },
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Replans.Should().Be(1, because: "one step failed and the plan was revised once");
        planner.ReplanCalls.Should().Be(1);
        attempts.Should().Be(2);
    }

    [Fact]
    public async Task RevisionIsBoundedRatherThanRepeatedUntilItWorks()
    {
        // The property that keeps a failing agent from becoming an expensive loop. A plan that
        // fails, proposes something similar and fails again is the normal failure mode of
        // replanning, not an unusual one.
        var planner = new ScriptedPlanner(
            first: Plan("a", "Try"),
            revised: Plan("a", "Try again"));

        var executor = Executor(planner, maxReplans: 2);

        var result = await executor.ExecuteAsync(
            "find the thing",
            ["get_order_status"],
            new FakeContext(),
            (step, inputs, token) => Task.FromResult(
                Result<string>.Failure(Error.Dependency("step.failed", "still failing"))),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue(because: "a run that could not recover still reports what it tried");
        result.Value.Replans.Should().Be(2, because: "MaxReplans is the ceiling");
        planner.ReplanCalls.Should().Be(2);
    }

    [Fact]
    public async Task APlanThatNeverFailsIsNeverRevised()
    {
        var planner = new ScriptedPlanner(first: Plan("a", "Look up the thing"));

        var result = await Executor(planner).ExecuteAsync(
            "find the thing",
            ["get_order_status"],
            new FakeContext(),
            (step, inputs, token) => Task.FromResult(Result<string>.Success("found it")),
            CancellationToken.None);

        result.Value.Replans.Should().Be(0);
        planner.ReplanCalls.Should().Be(0);
    }

    [Fact]
    public async Task AFailedRevisionKeepsTheWorkThatSucceeded()
    {
        // A failed recovery attempt must not discard the run. The steps that worked still worked,
        // and reporting them beats throwing them away because the revision would not parse.
        var planner = new ScriptedPlanner(
            first: Plan(("a", "Works"), ("b", "Fails")),
            revised: null);

        var result = await Executor(planner).ExecuteAsync(
            "find the thing",
            ["get_order_status"],
            new FakeContext(),
            (step, inputs, token) => Task.FromResult(step.Id == "b"
                ? Error.Dependency("step.failed", "no")
                : Result<string>.Success("established")),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        result.Value.Plan.Steps.Single(step => step.Id == "a")
            .Result.Should().Be("established");
    }

    private static PlanExecutor Executor(IPlanner planner, int maxReplans = 1) =>
        new(planner,
            new StaticOptionsMonitor<PlanningOptions>(new PlanningOptions
            {
                MaxReplans = maxReplans,
                MaxParallelSteps = 1
            }),
            new NoCheckpoints(),
            new NoJournal(),
            NullLogger<PlanExecutor>.Instance);

    private static Plan Plan(string id, string description) => Plan((id, description));

    private static Plan Plan(params (string Id, string Description)[] steps) => new()
    {
        Objective = "find the thing",
        Steps = steps
            .Select(step => new PlanStep { Id = step.Id, Description = step.Description })
            .ToList()
    };

    /// <summary>A planner whose answers the test chooses.</summary>
    private sealed class ScriptedPlanner : IPlanner
    {
        private readonly Plan _first;
        private readonly Plan? _revised;

        public ScriptedPlanner(Plan first, Plan? revised = null)
        {
            _first = first;
            _revised = revised;
        }

        public int ReplanCalls { get; private set; }

        public Task<Result<Plan>> PlanAsync(
            string goal, IReadOnlyList<string> capabilities, CancellationToken cancellationToken) =>
            Task.FromResult(Result<Plan>.Success(Copy(_first)));

        public Task<Result<Plan>> ReplanAsync(
            string goal, Plan failed, IReadOnlyList<string> capabilities, CancellationToken cancellationToken)
        {
            ReplanCalls++;

            return Task.FromResult(_revised is null
                ? Result<Plan>.Failure(Error.Dependency("plan.unusable", "the revision did not parse"))
                : Result<Plan>.Success(Copy(_revised)));
        }

        /// <summary>
        /// A fresh copy each time. The executor mutates step status, so handing back the same
        /// instance would make the second plan start where the first left off.
        /// </summary>
        private static Plan Copy(Plan plan) => new()
        {
            Objective = plan.Objective,
            Steps = plan.Steps
                .Select(step => new PlanStep { Id = step.Id, Description = step.Description })
                .ToList()
        };
    }

    private sealed class NoCheckpoints : IRunCheckpointStore
    {
        public Task SaveAsync<TState>(
            Guid executionId, TState state, int completedSteps, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<TState?> LoadAsync<TState>(Guid executionId, CancellationToken cancellationToken)
            where TState : class => Task.FromResult<TState?>(null);

        public Task ClearAsync(Guid executionId, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NoJournal : IRunJournal
    {
        public Task AppendAsync(
            Guid executionId,
            Domain.Entities.RunEventType type,
            CancellationToken cancellationToken,
            string? name = null,
            object? metadata = null,
            string? traceCorrelationId = null) => Task.CompletedTask;

        public Task<IReadOnlyList<RunJournalEntry>> ReadAsync(
            Guid executionId, int afterSequence, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RunJournalEntry>>([]);
    }

    /// <summary>A context that grants steps freely, so the test measures replanning and nothing else.</summary>
    private sealed class FakeContext : IWorkflowContext
    {
        public Guid ExecutionId { get; } = Guid.CreateVersion7();

        /// <summary>Nothing to isolate: this fake keeps no current step.</summary>
        public IDisposable IsolateCurrentStep() => new NoScope();

        private sealed class NoScope : IDisposable
        {
            public void Dispose() { }
        }

        public IList<Microsoft.Extensions.AI.AITool> Tools => [];

        public int RemainingToolCalls => 100;

        public int StepCount { get; private set; }

        public int ToolCallCount => 0;

        public Task<bool> BeginStepAsync(string actor, string name, CancellationToken cancellationToken)
        {
            StepCount++;
            return Task.FromResult(true);
        }

        public Task CompleteStepAsync(string summary, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task FailStepAsync(string reason, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<WorkflowStepScope?> BeginConcurrentStepAsync(
            string actor, string name, CancellationToken cancellationToken)
        {
            StepCount++;

            return Task.FromResult<WorkflowStepScope?>(
                new WorkflowStepScope(
                    new NoStateStore(), new NoJournal(), ExecutionId, Guid.CreateVersion7(), name, StepCount));
        }
    }

    private sealed class NoStateStore : IWorkflowStateStore
    {
        public Task<Guid> CreateAsync(
            string tenantId, string workflowName, string correlationId, string requestedBy,
            string input, CancellationToken cancellationToken,
            IEnumerable<string>? requestedByRoles = null) => Task.FromResult(Guid.CreateVersion7());

        public Task MarkRunningAsync(Guid executionId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task MarkCompletedAsync(
            Guid executionId, string result, int stepCount, int toolCallCount,
            CancellationToken cancellationToken, long? inputTokens = null, long? outputTokens = null) =>
            Task.CompletedTask;

        public Task RecordProvenanceAsync(
            Guid executionId, string provenanceJson, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task MarkFailedAsync(
            Guid executionId, string error, CancellationToken cancellationToken,
            Domain.Entities.WorkflowStopReason reason = Domain.Entities.WorkflowStopReason.Fault) =>
            Task.CompletedTask;

        public Task MarkCancelledAsync(Guid executionId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<bool> TryPauseAsync(Guid executionId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<bool> TryResumeAsync(Guid executionId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<Domain.Entities.WorkflowStatus?> StatusAsync(
            Guid executionId, CancellationToken cancellationToken) =>
            Task.FromResult<Domain.Entities.WorkflowStatus?>(null);

        public Task MarkWaitingForApprovalAsync(Guid executionId, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task MarkWaitingForInputAsync(
            Guid executionId, string question, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<Guid> BeginStepAsync(
            Guid executionId, int sequence, string actor, string name, CancellationToken cancellationToken) =>
            Task.FromResult(Guid.CreateVersion7());

        public Task CompleteStepAsync(
            Guid stepId, string status, string summary, CancellationToken cancellationToken,
            long? inputTokens = null, long? outputTokens = null) => Task.CompletedTask;
    }
}
