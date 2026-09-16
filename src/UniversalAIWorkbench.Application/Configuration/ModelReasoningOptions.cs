namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>
/// How hard a model should think, per role.
/// </summary>
/// <remarks>
/// Per role rather than per call, because the role already says what kind of work it is. Intent
/// classification over a closed set of labels does not become more correct with more thinking, and
/// paying for deliberation there is pure latency; an analysis that has to weigh conflicting
/// evidence is the opposite. Letting each call site choose would put a reasoning-effort argument on
/// every method that happens to talk to a model, and it would be set from whatever the author was
/// thinking about that day.
///
/// Values are names rather than token counts. Providers express this differently - an effort level,
/// a thinking budget, a separate model entirely - and the one thing they agree on is roughly what
/// "low" and "high" mean.
/// </remarks>
public sealed class ModelReasoningOptions
{
    public const string SectionName = "Reasoning";

    /// <summary>
    /// Effort per role name: <c>Chat</c>, <c>Fast</c>, <c>Reasoning</c>, <c>Vision</c>.
    ///
    /// A role with no entry sends nothing, which is not the same as sending "none" - see
    /// <see cref="ModelReasoningPolicy"/>.
    /// </summary>
    public IDictionary<string, string> Roles { get; set; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
}
