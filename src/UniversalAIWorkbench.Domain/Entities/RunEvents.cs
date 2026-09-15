namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// What kind of thing happened during a run.
///
/// A closed set rather than free text, because these are read by code as well as by people: the
/// stream endpoint and the resume path both branch on them, and a typo in a string would produce an
/// event nobody handles and nobody notices.
/// </summary>
public enum RunEventType
{
    RunStarted = 0,
    StepStarted = 1,
    StepCompleted = 2,
    StepFailed = 3,

    /// <summary>A plan was produced or revised. Metadata carries step count, not the plan.</summary>
    PlanRevised = 4,

    /// <summary>The run suspended: approval needed, clarification needed, or budget exhausted.</summary>
    InterruptRaised = 5,

    /// <summary>The run picked up from a checkpoint rather than from the beginning.</summary>
    RunResumed = 6,

    RunCompleted = 7,
    RunFailed = 8,
    RunCancelled = 9
}

/// <summary>
/// One thing that happened during a run, in order.
///
/// The journal exists because run history could say a run took four steps and eleven seconds but
/// not what happened in what order, and a suspended run could not say where it had got to. Steps
/// were persisted, but only as rows that were updated in place - so the record of a run was its
/// final state, and a run that ended badly had already overwritten the evidence.
///
/// **No payloads.** Metadata carries counts, names, reason codes and durations - never prompts,
/// arguments, tool results or retrieved text. Those live in the opt-in, self-expiring trace store,
/// and <see cref="TraceCorrelationId"/> is how a reader gets from an event to them when they exist
/// and have not expired. Keeping them apart is what lets the journal be retained for the life of
/// the run without becoming a second, permanent copy of everything a model saw.
/// </summary>
public sealed class RunEvent : TenantEntity
{
    public Guid WorkflowExecutionId { get; set; }

    /// <summary>
    /// Position in the run, starting at 1. Unique per run.
    ///
    /// The ordering the stream replays by, and the cursor a reconnecting client sends back as
    /// Last-Event-ID. A timestamp would not do: two events in the same millisecond are ordinary,
    /// and a client that resumed from a timestamp would silently skip one of them.
    /// </summary>
    public int Sequence { get; set; }

    public RunEventType Type { get; set; }

    /// <summary>
    /// Short label for a reader, e.g. the step name. Never a payload.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Counts, reason codes, durations - as JSON, because what is worth recording differs per
    /// event type and a column per field would be mostly nulls.
    /// </summary>
    public string? Metadata { get; set; }

    /// <summary>
    /// Where the payloads are, when tracing was on for this run.
    ///
    /// A pointer rather than the thing itself. Traces expire; the journal does not, so a reader
    /// following this may find nothing - which is the honest outcome and better than the journal
    /// having kept its own copy of prompts for ever.
    /// </summary>
    public string? TraceCorrelationId { get; set; }

    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Where a run had got to, so it can carry on rather than start again.
///
/// The problem it solves: an approval resume re-executed the workflow from the top. That was safe
/// only because the approval-gated workflows were short and had no un-gated write before their
/// approval point - a coincidence of the current workflows, not a property of the design. The first
/// workflow to write something before asking would repeat that write on every resume.
///
/// One row per run, replaced as it advances. Not a history: the journal is the history, and keeping
/// every checkpoint would be storing the same growing blob once per step.
/// </summary>
public sealed class RunCheckpoint : TenantEntity
{
    public Guid WorkflowExecutionId { get; set; }

    /// <summary>
    /// The plan and the results of the steps that finished, as JSON.
    ///
    /// Step results are genuinely needed to continue - a later step consumes what an earlier one
    /// established - so this is the one place run state is persisted rather than pointed at. It is
    /// bounded by the plan's step limit and by summarising each result, so it cannot grow with the
    /// size of what a tool returned.
    /// </summary>
    public required string State { get; set; }

    /// <summary>How many steps had completed when this was written. For logs and for the UI.</summary>
    public int CompletedSteps { get; set; }
}
