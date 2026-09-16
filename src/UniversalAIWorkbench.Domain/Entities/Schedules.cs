namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>What a schedule starts when it fires.</summary>
public enum ScheduleKind
{
    /// <summary>A workflow, by name.</summary>
    Workflow = 0,

    /// <summary>An agent, by name, against a goal.</summary>
    Agent = 1
}

/// <summary>
/// Work the platform starts on its own, on a cron expression.
///
/// The reason this is a table rather than a background loop with a timer: a scheduled run is still
/// a run, and every guarantee the platform makes about runs comes from the queue - tenancy,
/// authorization, budgets, the audit trail, resumption after a restart. A scheduler that invoked
/// agents directly would be a second way into the system with none of that, and it would be the
/// way that ran unattended at three in the morning.
///
/// So a schedule does exactly one thing when it fires: it writes a row to the same queue a person
/// would. Everything after that is indistinguishable from work somebody asked for.
/// </summary>
public sealed class Schedule : TenantEntity
{
    /// <summary>What this is for, in a person's words. Shown wherever the schedule is listed.</summary>
    public required string Name { get; set; }

    /// <summary>
    /// A standard five or six field cron expression, evaluated in UTC.
    ///
    /// UTC rather than a configurable zone, deliberately. A schedule that follows local time fires
    /// twice on one night a year and not at all on another, and the two occasions are exactly when
    /// nobody is watching. A deployment that needs local time can offset the expression, which at
    /// least makes the choice visible.
    /// </summary>
    public required string Cron { get; set; }

    public ScheduleKind Kind { get; set; }

    /// <summary>The workflow or agent name.</summary>
    public required string Target { get; set; }

    /// <summary>What to pass it - a goal for an agent, an input for a workflow.</summary>
    public required string Input { get; set; }

    /// <summary>
    /// The identity scheduled runs execute as.
    ///
    /// A named service account rather than the person who created the schedule. Their roles can be
    /// revoked, their account can be closed, and a job still running under it months later would be
    /// exercising permissions nobody reviewed. Naming the identity here makes the question "what may
    /// this job do" answerable from the row.
    /// </summary>
    public required string RunAsUser { get; set; }

    /// <summary>
    /// The roles that identity holds, comma-separated.
    ///
    /// Explicit rather than looked up, and this is the part that makes an unattended job safe to
    /// reason about. A job whose permissions came from a role map that somebody edits later would
    /// silently gain whatever was added to that role, at three in the morning, with no request to
    /// point at.
    /// </summary>
    public required string RunAsRoles { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>When it last started a run, or null if it never has.</summary>
    public DateTimeOffset? LastFiredAt { get; set; }

    /// <summary>
    /// The next time it is due.
    ///
    /// Stored rather than computed on every sweep so the due query is an indexed comparison instead
    /// of parsing every schedule's expression. Recomputed whenever it fires or the expression
    /// changes.
    /// </summary>
    public DateTimeOffset? NextDueAt { get; set; }

    public required string CreatedBy { get; set; }
}
