using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace UniversalAIWorkbench.Application.Observability;

/// <summary>
/// The platform's own spans and metrics.
///
/// Microsoft.Extensions.AI already emits spans for model calls, and ASP.NET Core emits them for
/// requests. Between those two sits everything this platform actually does - a capability being
/// authorized and run, a retrieval, a run waiting for a person - and none of it was visible as
/// telemetry. Capability durations were measured with a Stopwatch and written to the database and
/// the progress feed, neither of which is a place you can ask "which capability is slow".
///
/// Deliberately small. Four metrics and one activity source, chosen because each answers a question
/// somebody actually asks during an incident: what is slow, what is being refused, what is waiting
/// on a human, and how much of the model budget a tenant is using.
/// </summary>
public static class WorkbenchTelemetry
{
    public const string ActivitySourceName = "UniversalAIWorkbench";
    public const string MeterName = "UniversalAIWorkbench";

    /// <summary>Spans for platform work: capability invocation, retrieval, workflow steps.</summary>
    public static readonly ActivitySource Source = new(ActivitySourceName);

    private static readonly Meter Meter = new(MeterName);

    /// <summary>
    /// How long a capability took, tagged with its name and outcome.
    ///
    /// A histogram rather than a counter: the useful question is "what does this usually cost, and
    /// how bad is the tail", and an average hides both.
    /// </summary>
    public static readonly Histogram<double> CapabilityDuration = Meter.CreateHistogram<double>(
        "workbench.capability.duration", "ms", "Time taken by a capability invocation.");

    /// <summary>
    /// Refusals, by capability and reason code.
    ///
    /// Counted separately from failures because they mean opposite things: a fault invites a
    /// retry, a refusal will be refused again. A rising refusal count is also the signal that
    /// something is probing the tool surface.
    /// </summary>
    public static readonly Counter<long> CapabilityDenied = Meter.CreateCounter<long>(
        "workbench.capability.denied", "call", "Capability calls refused by permission, policy or risk.");

    /// <summary>Retrieval latency, so a slow answer can be attributed to search rather than the model.</summary>
    public static readonly Histogram<double> RetrievalDuration = Meter.CreateHistogram<double>(
        "workbench.retrieval.duration", "ms", "Time taken to retrieve grounding context.");

    /// <summary>
    /// Runs that stopped to wait for a person.
    ///
    /// Worth its own metric because it is the one kind of "stuck" that is working as designed, and
    /// a queue of them growing is an operational fact - nobody is approving - rather than a fault.
    /// </summary>
    /// <summary>
    /// Embeddings served from the cache rather than generated.
    ///
    /// Worth a metric rather than a log line because the question it answers is "is ingestion slow
    /// because the cache is not working?" - and that is a ratio over time, which a log cannot show.
    /// </summary>
    public static readonly Counter<long> EmbeddingCacheHits = Meter.CreateCounter<long>(
        "workbench.embedding.cache.hits", "embeddings", "Embeddings served from cache.");

    public static readonly Counter<long> EmbeddingCacheMisses = Meter.CreateCounter<long>(
        "workbench.embedding.cache.misses", "embeddings", "Embeddings that had to be generated.");

    public static readonly Counter<long> ApprovalsRequested = Meter.CreateCounter<long>(
        "workbench.approval.requested", "approval", "High-risk actions that paused for a human decision.");

    /// <summary>Decisions taken, tagged approved or rejected.</summary>
    public static readonly Counter<long> ApprovalsDecided = Meter.CreateCounter<long>(
        "workbench.approval.decided", "approval", "Approval decisions recorded.");
}
