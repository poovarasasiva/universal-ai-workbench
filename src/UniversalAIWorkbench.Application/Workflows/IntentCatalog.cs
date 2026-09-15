using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Workflows;

/// <summary>One routable destination, as the router describes it to a model.</summary>
/// <param name="Workflow">The workflow name. The router may only ever answer with one of these.</param>
public sealed record IntentOption(
    string Workflow, string Description, IReadOnlyList<string> Examples);

/// <summary>
/// What a request can be routed to.
///
/// This replaced a <c>RequestIntent</c> enum and a <c>switch</c> mapping its values to workflow
/// names. That arrangement had every problem the module split exists to fix: the set of things a
/// user might want was a closed enum in core, the mapping from intent to workflow was a second
/// hard-coded list in an API endpoint, and adding a workflow meant editing both - in core - even
/// when the workflow itself belonged to a module.
///
/// It also had a subtler fault. The enum and the workflow registry could disagree. `DataAnalysis`
/// was a perfectly good intent that mapped to `general-assistant`, and `CustomerInvestigation`
/// mapped to `order-status`; nothing would have told you if a workflow named in the switch had been
/// renamed or removed.
///
/// Built from the registered workflows instead, so the list of destinations is the list of things
/// that actually exist, and a module that contributes a workflow contributes a route by doing so.
/// </summary>
public sealed class IntentCatalog
{
    private readonly WorkflowRegistry _workflows;

    public IntentCatalog(WorkflowRegistry workflows) => _workflows = workflows;

    /// <summary>
    /// Where a request may be routed, for this caller.
    ///
    /// Filtered by permission at listing time rather than after choosing. Offering the model a
    /// destination the caller cannot start means the router's best answer is sometimes a refusal,
    /// and the user gets "you may not do that" for a question they never asked in those terms.
    /// Excluding it up front makes the router choose the best workflow the caller can actually run.
    /// </summary>
    public IReadOnlyList<IntentOption> OptionsFor(CallerContext caller) =>
        _workflows.Definitions
            .Where(definition => definition.Routable)
            .Where(definition => caller.Has(definition.RequiredPermission))
            .OrderBy(definition => definition.Name, StringComparer.Ordinal)
            .Select(definition => new IntentOption(
                definition.Name, definition.Description, definition.RoutingExamples))
            .ToList();

    /// <summary>
    /// The workflow to use when routing produced nothing usable.
    ///
    /// General assistance when the caller can run it: it grants no tools and makes no claim about
    /// what the user meant, so it is the choice that does least harm when the platform does not
    /// know. Falls back to any routable workflow the caller has, and to null when they have none -
    /// which the caller must treat as "cannot route", not as "use the first thing you find".
    /// </summary>
    public string? DefaultFor(CallerContext caller)
    {
        var options = OptionsFor(caller);

        return options.Any(option => option.Workflow == GeneralAssistant)
            ? GeneralAssistant
            : options.FirstOrDefault()?.Workflow;
    }

    /// <summary>
    /// Whether a name the model produced is one this caller may actually be routed to.
    ///
    /// The router's output is model text, and a workflow name a model invented is not something to
    /// act on. Every routing decision is checked against this before anything runs.
    /// </summary>
    public bool IsRoutable(string workflow, CallerContext caller) =>
        OptionsFor(caller).Any(option =>
            string.Equals(option.Workflow, workflow, StringComparison.Ordinal));

    private const string GeneralAssistant = "general-assistant";
}
