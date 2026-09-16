namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// A question the agent needs answered before it can sensibly continue.
/// </summary>
/// <param name="Question">
/// What to ask. Shown to a person verbatim, so it is written for them rather than for a model.
/// </param>
/// <param name="Why">
/// Why the agent is stuck, in its own words. An unverified claim, like any other model output, but
/// a person deciding whether to answer needs to know what hangs on it.
/// </param>
public sealed record ClarificationRequest(string Question, string Why);

/// <summary>
/// Collects the question raised during one run.
///
/// One question, not a list. An agent that could queue five questions would stop being an agent
/// that got stuck and become a form, and the person answering would be doing the work the agent was
/// asked to do. The first question wins; a second is ignored rather than overwriting, because the
/// first is the one the model raised before it knew it would be interrupted.
/// </summary>
public sealed class ClarificationCollector
{
    private ClarificationRequest? _request;

    public ClarificationRequest? Request => _request;

    public bool Asked => _request is not null;

    public void Ask(ClarificationRequest request) => _request ??= request;
}

/// <summary>
/// The collector for the run on this execution path.
///
/// Ambient for the same reason the token ledger and provenance are: the chat pipeline and the tool
/// factory are cached singletons, so there is no per-run object to thread this through without
/// rebuilding them per request. The alternative was passing a collector through every capability
/// signature, which would put a clarification parameter on tools that can never raise one.
/// </summary>
public static class AmbientClarification
{
    private static readonly AsyncLocal<ClarificationCollector?> Current = new();

    public static ClarificationCollector? Collector => Current.Value;

    /// <summary>Starts a collector for this run and returns it. Replaces any previous one.</summary>
    public static ClarificationCollector Begin()
    {
        var collector = new ClarificationCollector();
        Current.Value = collector;
        return collector;
    }

    public static void Clear() => Current.Value = null;
}
