using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// Durable record of one workflow run.
///
/// Persisted rather than held in memory because the API must stay stateless to scale
/// horizontally, and because a workflow suspended awaiting human approval may outlive the process
/// that started it.
/// </summary>
public sealed class WorkflowExecution : TenantEntity
{
    public required string WorkflowName { get; set; }

    public required string CorrelationId { get; set; }

    public required string RequestedBy { get; set; }

    /// <summary>
    /// The requester's roles, comma-separated.
    ///
    /// Roles rather than permissions, deliberately. A run that resumes after a restart is
    /// authorised by what the role grants now, not by what it granted when the run was accepted -
    /// so revoking a permission takes effect on work still in flight rather than only on work not
    /// yet started.
    /// </summary>
    public string? RequestedByRoles { get; set; }

    public WorkflowStatus Status { get; set; } = WorkflowStatus.Pending;

    /// <summary>The original request. Retained so a resumed run does not have to be re-elicited.</summary>
    public required string Input { get; set; }

    /// <summary>Serialized final result, populated only on completion.</summary>
    public string? Result { get; set; }

    /// <summary>
    /// What the agent asked the requester, while it is waiting for an answer.
    ///
    /// Cleared when answered, so a run carries at most one open question - see
    /// <see cref="ClarificationCollector"/> for why one rather than a queue.
    /// </summary>
    public string? PendingQuestion { get; set; }

    /// <summary>
    /// What they said.
    ///
    /// Kept after the run resumes rather than consumed, because it is part of how the run reached
    /// its answer: an audit that shows the agent asking and then shows a conclusion, with the
    /// human's contribution missing, describes a decision nobody can reconstruct.
    /// </summary>
    public string? Answer { get; set; }

    /// <summary>
    /// When the question was asked, so an unanswered one can be closed.
    ///
    /// Without it a run waits for ever: nothing else times out a suspended run, and "waiting for a
    /// person" is indistinguishable in the run list from "waiting for a person who is never
    /// coming". The same reasoning the approval deadline rests on, applied to the other thing a run
    /// can wait for.
    /// </summary>
    public DateTimeOffset? QuestionAskedAt { get; set; }

    public string? AnsweredBy { get; set; }

    public DateTimeOffset? AnsweredAt { get; set; }

    /// <summary>Safe error message. Internal detail stays in the logs.</summary>
    public string? Error { get; set; }

    /// <summary>
    /// Why the run stopped, when it stopped before completing.
    ///
    /// Status says a run ended; this says who ended it and why. Without it, an approver rejecting
    /// a cancellation and the requester abandoning their own request produced the identical row -
    /// Cancelled, "Stopped deliberately" - and the only way to tell them apart was to read the
    /// execution log and infer it. Those are different events with different accountability, and a
    /// reader should not have to reconstruct which one happened.
    /// </summary>
    public WorkflowStopReason StopReason { get; set; } = WorkflowStopReason.None;

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>
    /// True when the run was closed by reconciliation rather than by finishing.
    ///
    /// Needed because CompletedAt then records when the abandonment was NOTICED, not when the work
    /// stopped - nobody knows the latter, since the process that would have written it is gone.
    /// Without this flag the duration reads as hours of work that never happened, and a reader has
    /// no way to tell that row apart from a genuinely slow one.
    /// </summary>
    public bool Abandoned { get; set; }

    public int StepCount { get; set; }

    public int ToolCallCount { get; set; }

    public long? InputTokens { get; set; }

    public long? OutputTokens { get; set; }

    /// <summary>
    /// What produced this answer: agents and their instruction hashes, models per role, embedding
    /// version. JSON, because it is read whole and never queried by part.
    ///
    /// Identifiers and hashes only - never prompts, arguments or results. Those live in the opt-in,
    /// self-expiring trace store, which is what lets this be kept for the life of the run.
    ///
    /// Null on runs that recorded none, including every run from before provenance existed. Null
    /// means "not recorded"; it must never be read as "nothing ran".
    /// </summary>
    public string? Provenance { get; set; }

    // ---- Durable queueing ----------------------------------------------------------------
    //
    // The row is the queue. There was an in-memory channel, and everything in it was lost on
    // process exit: a deploy turned in-flight runs into Abandoned rows up to timeout + 5 minutes
    // later, and a run that had been accepted but not started simply never happened.
    //
    // Claiming is what makes that safe across more than one instance. A worker takes a row by
    // writing its own id and a lease expiry, and only a worker holding the lease runs it.

    /// <summary>
    /// The instance currently running this, or null when unclaimed. Not a lock: a lease.
    /// A lock held by a process that died is held forever.
    /// </summary>
    public string? ClaimedBy { get; set; }

    /// <summary>
    /// When the claim lapses. Renewed by a heartbeat while the run is alive, so a run that is
    /// genuinely working keeps its claim and a run whose process died loses it within one lease.
    /// </summary>
    public DateTimeOffset? LeaseExpiresAt { get; set; }

    /// <summary>
    /// Last sign of life from the worker.
    ///
    /// This is what makes an abandoned run's stop time knowable. Before it, CompletedAt recorded
    /// when the abandonment was noticed and nobody could say when the work actually stopped - the
    /// duration was suppressed rather than estimated because there was nothing honest to show.
    /// </summary>
    public DateTimeOffset? LastHeartbeatAt { get; set; }

    /// <summary>
    /// How many times this run has been started. Bounded, so a run that crashes the process that
    /// picks it up cannot be retried forever by every instance in turn.
    /// </summary>
    public int Attempts { get; set; }

    public List<WorkflowStep> Steps { get; set; } = [];

    public List<Approval> Approvals { get; set; } = [];
}

/// <summary>
/// Why a run stopped short of completing.
///
/// Deliberately separate from <see cref="WorkflowStatus"/> rather than added to it. A rejected run
/// and a cancelled run are the same state - stopped, deliberately, without completing - reached
/// for different reasons by different people. Modelling the reason as another status would double
/// the terminal states while changing nothing a client does with them; modelling it as a reason
/// says exactly what differs.
/// </summary>
public enum WorkflowStopReason
{
    /// <summary>Still running, or finished normally. Nothing stopped it.</summary>
    None = 0,

    /// <summary>The person who started it cancelled it.</summary>
    Requester = 1,

    /// <summary>An approver rejected the action at the approval gate. Nothing was changed.</summary>
    Approver = 2,

    /// <summary>The run exceeded its own timeout.</summary>
    Timeout = 3,

    /// <summary>
    /// The process running it went away - a restart, a crash - and reconciliation closed the row.
    ///
    /// Related to <see cref="WorkflowExecution.Abandoned"/>, which is kept separately because it
    /// answers a narrower question: whether the recorded duration means anything. Every abandoned
    /// run has this reason; the flag exists so the duration logic does not have to know about stop
    /// reasons at all.
    /// </summary>
    Abandoned = 4,

    /// <summary>Something went wrong. Error carries a safe description.</summary>
    Fault = 5,
}

public enum WorkflowStatus
{
    Pending = 0,
    Running = 1,
    WaitingForApproval = 2,
    Completed = 3,
    Failed = 4,
    Cancelled = 5,

    /// <summary>
    /// Stopped on purpose, and expected to continue.
    ///
    /// Distinct from Cancelled, which is terminal: a paused run still has a checkpoint and a place
    /// to carry on from. Collapsing the two would mean the only way to stop a long run for an hour
    /// was to lose it.
    ///
    /// A new value rather than a reworking of the enum, so every row written before this keeps its
    /// meaning. The claim query matches Pending and lapsed-lease Running only, so a paused row is
    /// invisible to workers without the query knowing this value exists.
    /// </summary>
    Paused = 6,

    /// <summary>
    /// Stopped because the agent asked the requester a question.
    ///
    /// Distinct from WaitingForApproval, which it superficially resembles. The difference is who
    /// is being asked and what for: an approval asks a second person to permit something, a
    /// question asks the requester for a fact only they have. Collapsing them would put questions
    /// into the approvers' queue, where the people who can answer are not the people looking.
    /// </summary>
    WaitingForInput = 7
}

/// <summary>
/// One observable step of a run. Holds execution metadata and evidence only - never the internal
/// reasoning of the model, which the response contract deliberately excludes.
/// </summary>
public sealed class WorkflowStep
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid WorkflowExecutionId { get; set; }

    public int Sequence { get; set; }

    /// <summary>Agent or component that performed the step, e.g. "ResearchAgent".</summary>
    public required string Actor { get; set; }

    public required string Name { get; set; }

    public required string Status { get; set; }

    /// <summary>Short human-readable outcome for the UI timeline.</summary>
    public string? Summary { get; set; }

    public string? Tool { get; set; }

    public long DurationMs { get; set; }

    /// <summary>
    /// Tokens consumed by this step, when the provider reported them.
    ///
    /// The run already carried totals, which answer "what did this cost" but not "which step cost
    /// it" - and on a run that went wrong those are different questions. A retrieval step that
    /// quietly packed forty thousand tokens of context is invisible in a total and obvious here.
    ///
    /// Null rather than zero when unknown. Not every provider reports usage, and a zero would read
    /// as a step that cost nothing.
    /// </summary>
    public long? InputTokens { get; set; }

    public long? OutputTokens { get; set; }

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>
/// A pending or decided human approval for a high-risk action.
///
/// The action has not happened while this is pending. Approval is recorded against the specific
/// arguments that were shown to the approver, so a model cannot obtain consent for one action and
/// then perform a different one.
/// </summary>
public sealed class Approval
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid WorkflowExecutionId { get; set; }

    public required string TenantId { get; set; }

    public required string CapabilityName { get; set; }

    public RiskLevel Risk { get; set; }

    /// <summary>Serialized arguments exactly as they will be executed.</summary>
    public required string Arguments { get; set; }

    /// <summary>Hash of the arguments, compared at execution time to detect substitution.</summary>
    public required string ArgumentsHash { get; set; }

    /// <summary>
    /// Arguments an approver changed before approving, or null if nobody changed them.
    ///
    /// Held separately from <see cref="Arguments"/> so the record keeps both what the model asked
    /// for and what a person decided it should be. Collapsing them would lose the more interesting
    /// half of the story - that a human disagreed with the model and by how much.
    ///
    /// This is also what the capability layer executes. The workflow re-runs from the top after an
    /// approval, and the model would produce its original arguments again, so without an override
    /// the edit would be silently discarded and the action would run as first proposed.
    /// </summary>
    public string? EditedArguments { get; set; }

    public string? EditedBy { get; set; }

    public DateTimeOffset? EditedAt { get; set; }

    /// <summary>Model-stated reason, shown to the approver as an unverified claim.</summary>
    public required string Rationale { get; set; }

    public required string ExpectedEffect { get; set; }

    /// <summary>
    /// How many distinct people must approve before this is granted.
    ///
    /// Distinct is the whole point - one person approving twice is one opinion, and a second
    /// approval that can come from the same account is a formality rather than a control. Enforced
    /// by a unique index on (approval, approver) rather than by a check in the service, because the
    /// two decisions arrive on separate requests that can race.
    /// </summary>
    public int ApprovalsRequired { get; set; } = 1;

    /// <summary>The role an approver must hold, or null for anyone who can reach the queue.</summary>
    public string? ApproverRole { get; set; }

    /// <summary>
    /// Who started the run this action belongs to.
    ///
    /// Stored so separation of duty can be enforced: the person who asked for something may not be
    /// the person who permits it. Without that, an approval gate is a dialog box the requester
    /// clicks through.
    /// </summary>
    public required string RequestedBy { get; set; }

    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;

    /// <summary>
    /// The approver, or the last of them when several were required.
    ///
    /// The full set is in <see cref="ApprovalVote"/>; this is for display and for the grant record.
    /// </summary>
    public string? DecidedBy { get; set; }

    public string? DecisionReason { get; set; }

    public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? DecidedAt { get; set; }

    /// <summary>After this time the request is treated as expired rather than approved.</summary>
    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow.AddHours(24);

    /// <summary>
    /// What happens when that time passes with nobody having decided.
    ///
    /// Comes from the policy rule that demanded the approval. Never approves - see
    /// <see cref="PolicyTimeoutAction"/>.
    /// </summary>
    public PolicyTimeoutAction TimeoutAction { get; set; } = PolicyTimeoutAction.Reject;

    /// <summary>
    /// When this was escalated, or null.
    ///
    /// Present so escalation happens at most once. An approval that re-escalated on every expiry
    /// would extend its own deadline forever, which is the same as having no deadline - and the
    /// action would sit approvable indefinitely rather than being refused.
    /// </summary>
    public DateTimeOffset? EscalatedAt { get; set; }
}

/// <summary>
/// One person's decision on one approval.
///
/// A row per approver rather than a count on the approval, so "who approved this refund" is
/// answerable months later, and so the uniqueness of approvers is a database constraint instead of
/// a read-then-write in application code that two concurrent decisions could both pass.
/// </summary>
public sealed class ApprovalVote
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid ApprovalId { get; set; }

    public required string TenantId { get; set; }

    public required string DecidedBy { get; set; }

    public bool Approved { get; set; }

    public string? Reason { get; set; }

    public DateTimeOffset DecidedAt { get; set; } = DateTimeOffset.UtcNow;
}

public enum ApprovalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Expired = 3
}

/// <summary>Persisted audit record. Append-only from the perspective of application code.</summary>
public sealed class AuditRecord
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string CorrelationId { get; set; }

    public required string TenantId { get; set; }

    public required string UserId { get; set; }

    public required string Action { get; set; }

    public string? Resource { get; set; }

    public string? Tool { get; set; }

    public RiskLevel Risk { get; set; }

    public required string Result { get; set; }

    public string? ReasonCode { get; set; }

    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// One tenant's model token consumption for one UTC day.
///
/// Kept in the database rather than a cache because a quota that resets when a cache evicts is one
/// you get around by waiting. The volume is trivial - a row per tenant per day - and the accounting
/// has to be right more than it has to be fast.
/// </summary>
public sealed class TokenUsageRecord
{
    public required string TenantId { get; set; }

    /// <summary>
    /// Who spent it, or empty for work no person asked for - a schedule, a background reconcile.
    ///
    /// Empty rather than null because it is part of the key, and a nullable key column makes every
    /// upsert conflict clause conditional. "Nobody" is a real and common case here, and it gets one
    /// row per tenant per day like any other spender.
    /// </summary>
    public string UserId { get; set; } = string.Empty;

    /// <summary>The UTC day this covers. UTC so a budget resets at one moment for every tenant.</summary>
    public DateOnly UsageDate { get; set; }

    public long InputTokens { get; set; }

    public long OutputTokens { get; set; }

    /// <summary>Denormalised so the quota check is a single column read on the hot path.</summary>
    public long TotalTokens { get; set; }

    /// <summary>
    /// What those tokens cost, for the calls that had a price.
    ///
    /// Accumulated rather than derived, because a day's tokens may span several models at
    /// different prices and no single multiplication recovers that afterwards. Unpriced calls add
    /// nothing, so this is a floor on the bill and never an overstatement.
    /// </summary>
    public decimal Cost { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// An administrator's stored decision about one capability, for one tenant.
///
/// Stored per tenant rather than globally: two tenants on one deployment have different ideas
/// about what their people may do, and a global switch would let one of them turn a capability
/// off for everybody.
/// </summary>
public sealed class CapabilityPolicyRecord
{
    public required string TenantId { get; set; }

    public required string CapabilityName { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Roles that may use it, as a comma-separated list. Empty means no additional restriction.
    ///
    /// A delimited string rather than a join table: the list is a handful of short role names
    /// read as a unit and never queried across, so a second table would add a join to every
    /// authorization read to buy nothing.
    /// </summary>
    public string AllowedRoles { get; set; } = string.Empty;

    /// <summary>
    /// Conditional rules as JSON, empty when there are none.
    ///
    /// JSON rather than tables because a rule set is read and written whole, never queried across -
    /// nothing asks "which tenants have a rule mentioning amount". Normalising it would add three
    /// tables and a join to the authorization path to support a query nobody makes.
    /// </summary>
    public string RulesJson { get; set; } = string.Empty;

    /// <summary>
    /// Incremented on every save, and recorded in a run's provenance.
    ///
    /// Without it an audited decision can only be explained by the rules as they stand now, which
    /// is exactly the wrong time: the interesting question is always what was in force when the
    /// decision was made.
    /// </summary>
    public int Version { get; set; } = 1;

    /// <summary>Who last changed it. The audit trail holds the full history; this is for display.</summary>
    public required string UpdatedBy { get; set; }

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
