namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// How far a memory reaches.
///
/// The scope decides who a memory can affect, which makes it the most important field here. A
/// mistake in it is not a bad recall - it is one person's information appearing in another person's
/// answer.
/// </summary>
public enum MemoryScope
{
    /// <summary>One thread. Forgotten with it, and never recalled into another.</summary>
    Conversation = 0,

    /// <summary>
    /// One person, across their threads. The scope this feature exists for, and the one that
    /// carries the isolation risk.
    /// </summary>
    User = 1,

    /// <summary>
    /// One agent's own accumulated experience, shared by everyone who runs it.
    ///
    /// Deliberately not a place for anything a user said. An episode records that a *kind* of
    /// approach worked, not what anybody's data was.
    /// </summary>
    Agent = 2,

    /// <summary>
    /// The whole tenant. Facts an organisation holds, not a person - so this is the one scope
    /// where recall across users is the point rather than a bug.
    /// </summary>
    Tenant = 3
}

/// <summary>What kind of thing is remembered.</summary>
public enum MemoryKind
{
    /// <summary>Something asserted to be true. "The primary contact is Dana."</summary>
    Fact = 0,

    /// <summary>How somebody wants to be dealt with. "Prefers short answers, no bullet lists."</summary>
    Preference = 1,

    /// <summary>
    /// What happened on a run, and how it went.
    ///
    /// Derived by the platform rather than asserted by a model: goal, outcome, and failure reason.
    /// Never the content of what was retrieved or returned.
    /// </summary>
    Episode = 2
}

/// <summary>
/// Something the platform remembers between conversations.
///
/// The problem: every thread started from nothing. A user who had explained their situation once
/// explained it again the next day, and an agent that had already discovered a particular approach
/// did not work discovered it again.
///
/// Three rules this is built around, in order of how badly breaking them would matter:
///
/// 1. **A user-scoped memory is recalled for that user and no other.** Enforced by the query, not
///    by a prompt. The tenant filter is the outer boundary and the user id is the inner one, and
///    neither is optional for a user-scoped read.
/// 2. **Writes go through capabilities**, so remembering is authorized, policy-checked and audited
///    like anything else the platform does. A model that could write memory directly would have a
///    channel for putting text in front of a future reader with nothing in between.
/// 3. **A person can see and delete their own.** Memory that cannot be inspected is a system
///    quietly accumulating claims about somebody with no way for them to disagree.
/// </summary>
public sealed class Memory : TenantEntity
{
    /// <summary>
    /// Who it belongs to. Required even for Tenant and Agent scope, where it records the author
    /// rather than the audience - somebody wrote it, and that is worth keeping.
    /// </summary>
    public required string UserId { get; set; }

    public MemoryScope Scope { get; set; } = MemoryScope.User;

    public MemoryKind Kind { get; set; } = MemoryKind.Fact;

    /// <summary>
    /// The thread this belongs to, for Conversation scope. Null otherwise.
    /// </summary>
    public Guid? ConversationId { get; set; }

    /// <summary>The agent this belongs to, for Agent scope. Null otherwise.</summary>
    public string? AgentName { get; set; }

    /// <summary>
    /// What is remembered, in one short statement.
    ///
    /// Bounded deliberately. A memory is a fact to carry forward, not a transcript, and an
    /// unbounded one would let a conversation's whole content be smuggled into a store with
    /// different retention rules from the one it came out of.
    /// </summary>
    public required string Content { get; set; }

    /// <summary>The run that produced it, for an episode. Null for anything a person asserted.</summary>
    public Guid? SourceRunId { get; set; }

    /// <summary>
    /// When it stops being recalled.
    ///
    /// Stamped at write from the scope's retention, like a trace. A memory that never expires is a
    /// claim about somebody that outlives its own usefulness, and the cost of being wrong grows
    /// with time - a preference from two years ago is more likely to be wrong than absent.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>
    /// When it was last recalled. Used for ordering, so what gets used stays reachable.
    /// </summary>
    public DateTimeOffset? LastRecalledAt { get; set; }
}
