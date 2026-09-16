namespace UniversalAIWorkbench.Application.Workflows;

/// <summary>
/// Running total of the tokens a single run has spent so far.
///
/// Counters, read as deltas. A step's cost is the difference between the totals when it started and
/// when it finished, which means no model call site has to know what step it is inside - a thing no
/// call site reliably knows, since a tool-calling conversation makes several round trips from one
/// step and a workflow may run two steps concurrently.
///
/// Absent usage is not zero. Some local providers report no usage at all, and counting that as zero
/// would produce a run that looks free rather than one whose cost is unknown. Nothing is added when
/// nothing was reported, and a step that saw no reported usage records null.
/// </summary>
public sealed class RunTokenLedger
{
    private long _input;
    private long _output;
    private long _reportedCalls;

    public long Input => Interlocked.Read(ref _input);

    public long Output => Interlocked.Read(ref _output);

    /// <summary>
    /// How many model calls actually reported usage.
    ///
    /// The difference between "this cost nothing" and "nobody told us what this cost". Without it a
    /// run against a provider that never reports usage is indistinguishable from a run that never
    /// called a model.
    /// </summary>
    public long ReportedCalls => Interlocked.Read(ref _reportedCalls);

    /// <summary>
    /// What this run has cost so far, or null when nothing it called had a price.
    ///
    /// Accumulated as calls happen rather than derived at the end from token totals, because a run
    /// can use several models and their prices differ - totalling the tokens and multiplying by one
    /// price would be wrong in whichever direction the cheaper model was used more.
    ///
    /// Null rather than zero when no priced call has been made. "This cost nothing" and "nobody
    /// has priced what this used" are different facts, and a budget that treats the second as the
    /// first would never stop anything on an unpriced model.
    /// </summary>
    public decimal? Cost
    {
        get
        {
            lock (_costLock)
            {
                return _pricedCalls == 0 ? null : _cost;
            }
        }
    }

    private readonly Lock _costLock = new();
    private decimal _cost;
    private long _pricedCalls;

    /// <summary>Adds the cost of one call. Ignored when the model has no price.</summary>
    public void AddCost(decimal? cost)
    {
        if (cost is not { } amount)
        {
            return;
        }

        // A lock rather than Interlocked: decimal is not one of the types Interlocked handles, and
        // the contention here is a handful of model calls per run.
        lock (_costLock)
        {
            _cost += amount;
            _pricedCalls++;
        }
    }

    public void Add(long? inputTokens, long? outputTokens)
    {
        if (inputTokens is null && outputTokens is null)
        {
            return;
        }

        Interlocked.Add(ref _input, inputTokens ?? 0);
        Interlocked.Add(ref _output, outputTokens ?? 0);
        Interlocked.Increment(ref _reportedCalls);
    }

    /// <summary>A point-in-time reading, for subtracting later.</summary>
    public RunTokenReading Read() => new(Input, Output, ReportedCalls);
}

/// <summary>One reading of the ledger.</summary>
public readonly record struct RunTokenReading(long Input, long Output, long ReportedCalls)
{
    /// <summary>
    /// What was spent between this reading and a later one.
    ///
    /// Returns nulls when no call in between reported usage, so an unmeasured step is stored as
    /// unknown rather than as free.
    /// </summary>
    public (long? Input, long? Output) Since(RunTokenReading later) =>
        later.ReportedCalls == ReportedCalls
            ? (null, null)
            : (later.Input - Input, later.Output - Output);
}

/// <summary>
/// The ledger for the run the current asynchronous flow belongs to.
///
/// An AsyncLocal for the same reason <c>AmbientTenant</c> is one, and with the same discomfort: the
/// chat pipeline is built once and cached per model, so it cannot have a per-run dependency
/// injected. The alternative is threading a ledger through ChatService, StructuredOutputService,
/// every agent and every workflow - a list of places to forget, where forgetting silently produces
/// a run with no recorded cost rather than a compile error.
///
/// Null outside a run - a chat request, a startup task, a test - and the recorder simply does
/// nothing, which is correct: there is no run to attribute the tokens to.
/// </summary>
public static class AmbientRunTokens
{
    private static readonly AsyncLocal<RunTokenLedger?> Value = new();

    public static RunTokenLedger? Current => Value.Value;

    /// <summary>
    /// Attaches a ledger to the current flow, restoring the previous one when disposed.
    ///
    /// Restoring rather than clearing, because the background runner processes one execution after
    /// another on the same flow and nesting must behave.
    /// </summary>
    public static IDisposable Use(RunTokenLedger ledger) => new Scope(ledger);

    private sealed class Scope : IDisposable
    {
        private readonly RunTokenLedger? _previous;
        private bool _disposed;

        public Scope(RunTokenLedger? ledger)
        {
            _previous = Value.Value;
            Value.Value = ledger;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Value.Value = _previous;
        }
    }
}
