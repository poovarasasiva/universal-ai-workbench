using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Chat threads over PostgreSQL.
///
/// Two scoping rules, applied on every query without exception:
///
/// Tenant comes from the caller's token and is passed in explicitly rather than taken from ambient
/// context, because this runs from background work as well as from requests.
///
/// User is the one the global query filter cannot express. A conversation is private to the person
/// who had it, so every read and write carries the user predicate. "Belongs to someone else" and
/// "does not exist" return the same answer deliberately: a different answer would let the API be
/// used to discover which thread ids are real.
///
/// <see cref="ConversationMessage"/> is not a tenant entity and carries no filter of its own. It is
/// reached only through its conversation, which is filtered - so this class is the single access
/// path, and a direct query elsewhere against the messages table would not be scoped.
/// </summary>
public sealed class ConversationStore : IConversationStore
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;

    public ConversationStore(IDbContextFactory<WorkbenchDbContext> factory) => _factory = factory;

    public async Task<Conversation?> GetAsync(
        Guid id, string tenantId, string userId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await db.Conversations
            .AsNoTracking()
            .Include(conversation => conversation.Messages.OrderBy(message => message.Sequence))
            .FirstOrDefaultAsync(
                conversation => conversation.Id == id
                    && conversation.TenantId == tenantId
                    && conversation.UserId == userId,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ConversationSummary>> ListAsync(
        string tenantId, string userId, int take, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Projected rather than materialised: a thread list needs five columns, and loading whole
        // conversations to show their titles would pull every message in every thread.
        return await db.Conversations
            .AsNoTracking()
            .Where(conversation => conversation.TenantId == tenantId && conversation.UserId == userId)
            .OrderByDescending(conversation => conversation.LastMessageAt)
            .Take(take)
            .Select(conversation => new ConversationSummary(
                conversation.Id,
                conversation.Title,
                conversation.MessageCount,
                conversation.LastMessageAt,
                conversation.CreatedAt))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<Conversation> CreateAsync(
        string tenantId, string userId, string? title, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var conversation = new Conversation
        {
            TenantId = tenantId,
            UserId = userId,
            Title = title,
            LastMessageAt = DateTimeOffset.UtcNow
        };

        db.Conversations.Add(conversation);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return conversation;
    }

    public async Task<bool> AppendAsync(
        Guid conversationId,
        string tenantId,
        string userId,
        IReadOnlyList<NewMessage> messages,
        CancellationToken cancellationToken)
    {
        if (messages.Count == 0)
        {
            return true;
        }

        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var conversation = await db.Conversations
            .FirstOrDefaultAsync(
                candidate => candidate.Id == conversationId
                    && candidate.TenantId == tenantId
                    && candidate.UserId == userId,
                cancellationToken)
            .ConfigureAwait(false);

        if (conversation is null)
        {
            return false;
        }

        // Read from the table rather than trusting the denormalised counter. Two turns appended
        // concurrently would otherwise both claim the same sequence, and the unique index would
        // reject the second - which is the right outcome, but this makes it rare rather than
        // routine.
        var lastSequence = await db.ConversationMessages
            .Where(message => message.ConversationId == conversationId)
            .Select(message => (int?)message.Sequence)
            .MaxAsync(cancellationToken)
            .ConfigureAwait(false) ?? 0;

        var now = DateTimeOffset.UtcNow;

        foreach (var message in messages)
        {
            db.ConversationMessages.Add(new ConversationMessage
            {
                ConversationId = conversationId,
                Sequence = ++lastSequence,
                Role = message.Role,
                Text = message.Text,
                ModelId = message.ModelId,
                CorrelationId = message.CorrelationId,
                CreatedAt = now
            });
        }

        conversation.MessageCount = lastSequence;
        conversation.LastMessageAt = now;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> DeleteAsync(
        Guid id, string tenantId, string userId, CancellationToken cancellationToken)
    {
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var deleted = await db.Conversations
            .Where(conversation => conversation.Id == id
                && conversation.TenantId == tenantId
                && conversation.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        return deleted > 0;
    }
}
