using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Application.Chat;

/// <summary>One thread, as it appears in a list.</summary>
public sealed record ConversationSummary(
    Guid Id,
    string? Title,
    int MessageCount,
    DateTimeOffset LastMessageAt,
    DateTimeOffset CreatedAt);

/// <summary>A turn to append. The store assigns the sequence.</summary>
public sealed record NewMessage(
    ConversationRole Role,
    string Text,
    string? ModelId = null,
    string? CorrelationId = null);

/// <summary>
/// Persistence for chat threads.
///
/// Every method takes both tenant and user. Tenancy is already enforced by a global query filter,
/// but a thread is private to the person who had it: two colleagues in one tenant must not read
/// each other's conversations, and that predicate is explicit here rather than inherited.
/// </summary>
public interface IConversationStore
{
    Task<Conversation?> GetAsync(
        Guid id, string tenantId, string userId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ConversationSummary>> ListAsync(
        string tenantId, string userId, int take, CancellationToken cancellationToken);

    Task<Conversation> CreateAsync(
        string tenantId, string userId, string? title, CancellationToken cancellationToken);

    /// <summary>
    /// Appends turns and updates the thread's counters in one unit of work. Returns false when the
    /// conversation does not exist, or belongs to someone else - which are the same answer to the
    /// caller on purpose, so the API cannot be used to discover that a thread exists.
    /// </summary>
    Task<bool> AppendAsync(
        Guid conversationId,
        string tenantId,
        string userId,
        IReadOnlyList<NewMessage> messages,
        CancellationToken cancellationToken);

    Task<bool> DeleteAsync(
        Guid id, string tenantId, string userId, CancellationToken cancellationToken);
}
