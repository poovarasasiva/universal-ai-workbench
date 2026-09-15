using System.ComponentModel.DataAnnotations;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Memory;

/// <summary>What to remember.</summary>
public sealed record MemoryWrite(
    string Content,
    MemoryScope Scope = MemoryScope.User,
    MemoryKind Kind = MemoryKind.Fact,
    Guid? ConversationId = null,
    string? AgentName = null,
    Guid? SourceRunId = null);

/// <summary>One remembered thing, as a reader receives it.</summary>
public sealed record MemoryItem(
    Guid Id,
    string Content,
    MemoryScope Scope,
    MemoryKind Kind,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt);

/// <summary>
/// What the platform remembers between conversations.
///
/// The isolation rule is the whole contract and is enforced here rather than by a caller: a
/// user-scoped memory is recalled for that user and no other, inside one tenant. Every method takes
/// the caller rather than reading an ambient identity, because a store that can be asked "recall
/// everything" is one query away from being asked it.
/// </summary>
public interface IMemoryStore
{
    /// <summary>Writes a memory. Returns what was stored, including its expiry.</summary>
    Task<MemoryItem> RememberAsync(
        CallerContext caller, MemoryWrite write, CancellationToken cancellationToken);

    /// <summary>
    /// Memories this caller may see, most relevant first.
    ///
    /// "Relevant" is deliberately simple - see <c>MemoryRecall</c> for why there is no embedding
    /// call here.
    /// </summary>
    Task<IReadOnlyList<MemoryItem>> RecallAsync(
        CallerContext caller,
        string? query,
        Guid? conversationId,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Everything this caller can see, newest first. For the "what do you know about me" view.</summary>
    Task<IReadOnlyList<MemoryItem>> ListAsync(
        CallerContext caller, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes one, if it belongs to this caller.
    ///
    /// Returns false rather than throwing when it does not. A caller must not be able to learn that
    /// a memory exists by the shape of the error they get for deleting somebody else's.
    /// </summary>
    Task<bool> ForgetAsync(CallerContext caller, Guid id, CancellationToken cancellationToken);

    /// <summary>Deletes every memory this caller owns. The "forget everything about me" button.</summary>
    Task<int> ForgetAllAsync(CallerContext caller, CancellationToken cancellationToken);
}

/// <summary>
/// How long each scope is kept, and how much of it is recalled.
///
/// Retention differs by scope because the cost of a stale memory does. A wrong preference is mildly
/// annoying; a wrong fact about somebody's account is repeated to them as though the platform knows
/// it. Facts therefore expire sooner than preferences, not later.
/// </summary>
public sealed class MemoryOptions
{
    public const string SectionName = "Memory";

    /// <summary>
    /// Off by default.
    ///
    /// Remembering across conversations is a change in what the platform is, not a tuning knob: it
    /// starts keeping statements about people between sessions. A deployment should turn that on
    /// deliberately.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>How many memories are put in front of the model per turn.</summary>
    [Range(1, 50)] public int RecallLimit { get; set; } = 8;

    /// <summary>
    /// Longest a single memory may be.
    ///
    /// A memory is a fact to carry forward, not a transcript. Without a bound, a conversation's
    /// whole content could be moved into a store with different retention from the one it came out
    /// of - which is a retention policy defeated by a tool call.
    /// </summary>
    [Range(16, 2_000)] public int MaxContentCharacters { get; set; } = 500;

    /// <summary>Most memories one caller may hold. Refused past it rather than silently trimmed.</summary>
    [Range(10, 10_000)] public int MaxPerUser { get; set; } = 500;

    [Range(1, 3650)] public int FactRetentionDays { get; set; } = 180;

    [Range(1, 3650)] public int PreferenceRetentionDays { get; set; } = 365;

    [Range(1, 3650)] public int EpisodeRetentionDays { get; set; } = 90;

    public int RetentionDaysFor(MemoryKind kind) => kind switch
    {
        MemoryKind.Preference => PreferenceRetentionDays,
        MemoryKind.Episode => EpisodeRetentionDays,
        _ => FactRetentionDays
    };
}

/// <summary>
/// Scores a memory against the current question.
///
/// **Why there is no embedding call here.** The plan called for memory vectors in the vector store.
/// This does word overlap and recency instead, for reasons that are about this platform rather than
/// about the technique:
///
/// - A caller's memories are bounded - a few hundred at most, by <c>MaxPerUser</c> - so this is a
///   scan over a small set, not a search over a corpus.
/// - It would add an embedding call to **every chat turn**, on a laptop-first deployment where the
///   model runtime is the scarce resource.
/// - The acceptance this has to meet is that a fact remembered in one conversation is recalled in
///   another for the same user and not another. Isolation is a query, not a ranking.
///
/// If memories per user ever stop being bounded, this is the thing to replace, and the interface
/// does not change when it is.
/// </summary>
public static class MemoryRecall
{
    public static double Score(string content, string? query, DateTimeOffset createdAt, DateTimeOffset now)
    {
        // Recency alone when there is nothing to match against - the opening turn of a thread, or a
        // listing. Newer is the only defensible order with no question to compare to.
        var ageDays = Math.Max(0, (now - createdAt).TotalDays);
        var recency = 1.0 / (1.0 + (ageDays / 30.0));

        if (string.IsNullOrWhiteSpace(query))
        {
            return recency;
        }

        var terms = Words(query);

        if (terms.Count == 0)
        {
            return recency;
        }

        var body = Words(content);
        var overlap = terms.Count(term => body.Contains(term));

        // Overlap dominates, recency breaks ties. A memory that matches the question is worth more
        // than a newer one that does not, but among equals the newer is likelier to still be true.
        return overlap + (recency * 0.1);
    }

    private static HashSet<string> Words(string text) =>
        text.Split(
                [' ', '\t', '\n', '\r', '.', ',', ';', ':', '!', '?', '"', '\'', '(', ')', '[', ']', '-', '/'],
                StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.ToLowerInvariant())
            // Short words match everything and mean nothing. Dropping them is what stops "the" and
            // "is" scoring every memory equally against every question.
            .Where(word => word.Length > 3)
            .ToHashSet(StringComparer.Ordinal);
}
