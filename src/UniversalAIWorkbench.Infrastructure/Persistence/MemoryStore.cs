using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Memory;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Memory over PostgreSQL.
///
/// The isolation rule lives in one method - <see cref="Visible"/> - and every read goes through it.
/// That is deliberate: a rule about who can see what, spread across four queries, is a rule with
/// four chances to be written slightly differently, and the one that is wrong is the one nobody
/// notices until it recalls a stranger's information.
/// </summary>
public sealed class MemoryStore : IMemoryStore
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;
    private readonly IOptionsMonitor<MemoryOptions> _options;

    public MemoryStore(
        IDbContextFactory<WorkbenchDbContext> factory, IOptionsMonitor<MemoryOptions> options)
    {
        _factory = factory;
        _options = options;
    }

    public async Task<MemoryItem> RememberAsync(
        CallerContext caller, MemoryWrite write, CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var content = write.Content.Trim();

        if (content.Length > options.MaxContentCharacters)
        {
            content = content[..options.MaxContentCharacters];
        }

        var record = new Domain.Entities.Memory
        {
            TenantId = caller.TenantId,
            UserId = caller.UserId,
            Scope = write.Scope,
            Kind = write.Kind,
            ConversationId = write.Scope == MemoryScope.Conversation ? write.ConversationId : null,
            AgentName = write.Scope == MemoryScope.Agent ? write.AgentName : null,
            Content = content,
            SourceRunId = write.SourceRunId,

            // Stamped at write from the scope's retention, like a trace. Computing it at read time
            // would mean changing a setting silently revived memories that had already expired.
            ExpiresAt = DateTimeOffset.UtcNow.AddDays(options.RetentionDaysFor(write.Kind))
        };

        db.Memories.Add(record);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Project(record);
    }

    public async Task<IReadOnlyList<MemoryItem>> RecallAsync(
        CallerContext caller,
        string? query,
        Guid? conversationId,
        int limit,
        CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;

        // Fetched, then ranked in memory. The set is bounded by MaxPerUser, so this is a scan over
        // a few hundred rows rather than a search over a corpus - and ranking in SQL would mean
        // the relevance rule lived in a place it could not be tested.
        var candidates = await Visible(db, caller, conversationId)
            .OrderByDescending(record => record.CreatedAt)
            .Take(_options.CurrentValue.MaxPerUser)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var ranked = candidates
            .Select(record => (record, score: MemoryRecall.Score(record.Content, query, record.CreatedAt, now)))
            .OrderByDescending(pair => pair.score)
            .Take(limit)
            .Select(pair => pair.record)
            .ToList();

        if (ranked.Count > 0)
        {
            // So what gets used stays reachable. Best effort: a failed touch must not fail a chat
            // turn, and the only thing lost is ordering fidelity.
            foreach (var record in ranked)
            {
                record.LastRecalledAt = now;
            }

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // Ignored deliberately. Recall is a read as far as the caller is concerned.
            }
        }

        return ranked.Select(Project).ToList();
    }

    public async Task<IReadOnlyList<MemoryItem>> ListAsync(
        CallerContext caller, int limit, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var records = await Visible(db, caller, conversationId: null)
            .OrderByDescending(record => record.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return records.Select(Project).ToList();
    }

    public async Task<bool> ForgetAsync(
        CallerContext caller, Guid id, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Scoped to what this caller owns, not merely to what they can see. A tenant-scoped memory
        // somebody else wrote is readable by everyone and deletable by its author - otherwise one
        // person could quietly remove an organisation's facts.
        var deleted = await db.Memories
            .Where(record => record.Id == id
                && record.TenantId == caller.TenantId
                && record.UserId == caller.UserId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);

        return deleted > 0;
    }

    public async Task<int> ForgetAllAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        await using var db = await _factory
            .CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await db.Memories
            .Where(record => record.TenantId == caller.TenantId && record.UserId == caller.UserId)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// What this caller may see. The only place the isolation rule is written.
    ///
    /// Four scopes, three of which narrow to this caller:
    ///
    /// - **User**: theirs alone. The rule that matters, and the one whose failure would put one
    ///   person's information into another's answer.
    /// - **Conversation**: theirs, and only in the thread it belongs to.
    /// - **Agent**: shared within the tenant, because an episode records that an approach worked,
    ///   never what anybody's data was.
    /// - **Tenant**: shared within the tenant by design.
    ///
    /// The tenant filter is applied explicitly as well as by the global query filter. Belt and
    /// braces on the one query where a missing tenant clause would be a cross-tenant read.
    /// </summary>
    private static IQueryable<Domain.Entities.Memory> Visible(
        WorkbenchDbContext db, CallerContext caller, Guid? conversationId)
    {
        var now = DateTimeOffset.UtcNow;

        return db.Memories.Where(record =>
            record.TenantId == caller.TenantId
            && (record.ExpiresAt == null || record.ExpiresAt > now)
            && (
                (record.Scope == MemoryScope.User && record.UserId == caller.UserId)
                || (record.Scope == MemoryScope.Conversation
                    && record.UserId == caller.UserId
                    && conversationId != null
                    && record.ConversationId == conversationId)
                || record.Scope == MemoryScope.Agent
                || record.Scope == MemoryScope.Tenant));
    }

    private static MemoryItem Project(Domain.Entities.Memory record) => new(
        record.Id, record.Content, record.Scope, record.Kind, record.CreatedAt, record.ExpiresAt);
}
