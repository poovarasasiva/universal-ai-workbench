using System.Text.Json;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Application.Workflows;

/// <summary>One journal entry, as a reader receives it.</summary>
public sealed record RunJournalEntry(
    int Sequence,
    RunEventType Type,
    string? Name,
    IReadOnlyDictionary<string, object?>? Metadata,
    string? TraceCorrelationId,
    DateTimeOffset At);

/// <summary>
/// The ordered record of what a run did.
///
/// Append-only by contract. Nothing updates an entry, which is what makes it a history rather than
/// a status: run history could already say a run took four steps, but every one of those rows had
/// been updated in place, so a run that ended badly had overwritten the evidence of how.
///
/// Writes are best-effort and must never fail a run. The journal is evidence about the work, not
/// part of it, and losing a run that produced a good answer because a metadata insert failed would
/// trade something valuable for something merely useful.
/// </summary>
public interface IRunJournal
{
    /// <summary>
    /// Appends an event, assigning the next sequence number for this run.
    ///
    /// The sequence is assigned inside the store rather than by the caller, because callers are
    /// concurrent - two workflow steps can run at once - and a number chosen before the write is a
    /// number two writers can choose at the same time. That exact bug already happened once with
    /// workflow step numbering, and it is not worth repeating.
    /// </summary>
    Task AppendAsync(
        Guid executionId,
        RunEventType type,
        CancellationToken cancellationToken,
        string? name = null,
        object? metadata = null,
        string? traceCorrelationId = null);

    /// <summary>Entries after <paramref name="afterSequence"/>, in order. Zero reads from the start.</summary>
    Task<IReadOnlyList<RunJournalEntry>> ReadAsync(
        Guid executionId, int afterSequence, CancellationToken cancellationToken);
}

/// <summary>
/// Where a run had got to.
///
/// Separate from the journal because they answer different questions and have different shapes: the
/// journal is append-only history, a checkpoint is mutable current position. Conflating them would
/// mean either replaying the whole journal to resume, or writing the growing state once per event.
/// </summary>
public interface IRunCheckpointStore
{
    /// <summary>Writes or replaces the checkpoint for a run.</summary>
    Task SaveAsync<TState>(
        Guid executionId, TState state, int completedSteps, CancellationToken cancellationToken);

    /// <summary>
    /// The checkpoint for a run, or null when there is none.
    ///
    /// Null means "start from the beginning" - which is correct for a run that never checkpointed
    /// and for every run that predates checkpointing.
    /// </summary>
    Task<TState?> LoadAsync<TState>(Guid executionId, CancellationToken cancellationToken)
        where TState : class;

    /// <summary>
    /// Removes the checkpoint once a run has finished.
    ///
    /// A completed run cannot be resumed, so its checkpoint is only a copy of state waiting to be
    /// misread. Deleting it also keeps the table proportional to work in flight rather than to
    /// everything that has ever run.
    /// </summary>
    Task ClearAsync(Guid executionId, CancellationToken cancellationToken);
}

/// <summary>Shared serializer settings, so a checkpoint written by one version reads in the next.</summary>
public static class RunStateJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };
}
