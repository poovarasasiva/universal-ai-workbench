using System.Threading.Channels;

namespace UniversalAIWorkbench.Application.Activity;

/// <summary>What kind of work an event describes. Drives the icon and grouping in the UI.</summary>
public enum ActivityKind
{
    Model = 0,
    Capability = 1,
    Retrieval = 2,
    Guardrail = 3,
    Workflow = 4,
}

/// <summary>How a piece of work ended, or that it has not.</summary>
public enum ActivityStatus
{
    Started = 0,
    Succeeded = 1,
    Failed = 2,
    Denied = 3,
    Skipped = 4,
}

/// <param name="Id">Correlates a Started event with the one that closes it.</param>
/// <param name="Detail">
/// Safe to show. Never arguments, never a prompt, never a model's reasoning - a panel that
/// displays execution detail is read over shoulders and pasted into tickets.
/// </param>
public sealed record ActivityEvent(
    string Id,
    ActivityKind Kind,
    ActivityStatus Status,
    string Label,
    string? Detail = null,
    long? DurationMs = null)
{
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Collects what the platform is doing while it does it, so the interface can show execution
/// rather than only its result.
///
/// Scoped to one request. Publishers - the capability invoker, the chat service, the retriever -
/// write to it through ordinary dependency injection; the streaming endpoint reads from it. A
/// request that nobody is streaming still publishes, which is what keeps the publishing sites free
/// of "is anyone listening?" branches.
///
/// The channel is bounded and drops the oldest event when full. That is deliberate: this is a
/// progress display, not an audit trail. The audit trail is in PostgreSQL, is append-only, and is
/// the thing that must never lose a record. Here, losing the twentieth tool call of a runaway loop
/// costs a line in a panel, while blocking the capability that produced it to preserve that line
/// would mean a diagnostic feature could stall real work.
/// </summary>
public sealed class ActivityRecorder
{
    /// <summary>
    /// Generous enough for any sane request and far below anything that would matter for memory.
    /// A chat turn produces perhaps a dozen events; the tool-call budget caps the rest.
    /// </summary>
    private const int Capacity = 256;

    private readonly Channel<ActivityEvent> _channel = Channel.CreateBounded<ActivityEvent>(
        new BoundedChannelOptions(Capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });

    /// <summary>Events published so far, kept so a non-streaming caller can still be told.</summary>
    private readonly List<ActivityEvent> _history = [];
    private readonly Lock _gate = new();

    public IReadOnlyList<ActivityEvent> History
    {
        get
        {
            lock (_gate)
            {
                return _history.ToArray();
            }
        }
    }

    /// <summary>
    /// Records an event. Never throws and never blocks.
    ///
    /// A publisher is in the middle of doing real work - executing a capability, calling a model -
    /// and telemetry must not be able to fail that work or slow it down. TryWrite on a
    /// drop-oldest channel gives both properties for free.
    /// </summary>
    public void Publish(ActivityEvent activity)
    {
        lock (_gate)
        {
            if (_history.Count < Capacity)
            {
                _history.Add(activity);
            }
        }

        _channel.Writer.TryWrite(activity);
    }

    /// <summary>Opens a piece of work and returns the id that closes it.</summary>
    public string Start(ActivityKind kind, string label, string? detail = null)
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        Publish(new ActivityEvent(id, kind, ActivityStatus.Started, label, detail));
        return id;
    }

    public void Finish(
        string id,
        ActivityKind kind,
        ActivityStatus status,
        string label,
        string? detail = null,
        long? durationMs = null) =>
        Publish(new ActivityEvent(id, kind, status, label, detail, durationMs));

    public IAsyncEnumerable<ActivityEvent> ReadAllAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAllAsync(cancellationToken);

    /// <summary>
    /// Signals that nothing more will be published, so a reader's loop ends rather than waiting.
    /// Called by whoever owns the request, never by a publisher.
    /// </summary>
    public void Complete() => _channel.Writer.TryComplete();
}
