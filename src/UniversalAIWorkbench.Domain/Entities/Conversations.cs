namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// Who said a thing. Deliberately two values.
///
/// There is no System role here because a system prompt is never persisted: it is owned by the
/// application and rebuilt on every call. Storing one would let an old conversation pin an old
/// prompt, and would put the rules of the assistant into a table a future feature might let a
/// caller write to.
/// </summary>
public enum ConversationRole
{
    User = 0,
    Assistant = 1
}

/// <summary>
/// A chat thread belonging to one user within one tenant.
///
/// Scoped to the user, not just the tenant. The global query filter covers tenancy, but two
/// colleagues in the same tenant must not read each other's threads, and that is an explicit
/// predicate on every read rather than something the filter does for us.
/// </summary>
public sealed class Conversation : TenantEntity
{
    public required string UserId { get; set; }

    /// <summary>
    /// Derived from the opening message rather than asked for. A thread nobody titles is still a
    /// thread somebody has to find again.
    /// </summary>
    public string? Title { get; set; }

    public DateTimeOffset LastMessageAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Denormalised so a list of threads does not need a join per row. Maintained on append,
    /// which is the only thing that changes it.
    /// </summary>
    public int MessageCount { get; set; }

    public List<ConversationMessage> Messages { get; set; } = [];
}

/// <summary>
/// One turn. Append-only in practice: a turn is a record of what was said, and editing history
/// after the model has already answered from it would make the thread describe a conversation that
/// never happened.
/// </summary>
public sealed class ConversationMessage
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid ConversationId { get; set; }

    /// <summary>Position in the thread, from 1. Assigned by the store, never by the caller.</summary>
    public int Sequence { get; set; }

    public ConversationRole Role { get; set; }

    public required string Text { get; set; }

    /// <summary>Which model produced an assistant turn. Null for a user turn.</summary>
    public string? ModelId { get; set; }

    /// <summary>
    /// Ties this turn to its request, so a message in a thread can be traced to the capability
    /// calls behind it in the audit trail.
    /// </summary>
    public string? CorrelationId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Conversation? Conversation { get; set; }
}
