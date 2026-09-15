using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.AI.Structured;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Agents;

/// <summary>
/// Chooses which workflow should answer a request.
///
/// Routing is the textbook case for a small fast model: the output space is tiny and the task is
/// shallow. Measured locally, the Fast role answers in roughly 300ms against roughly 35s for the
/// Chat model, and a multi-step workflow does this on every request.
///
/// But measurement also showed the small model classifying badly when asked in free text. Three
/// things fix that, and all three are needed: a constrained schema so it cannot answer with prose,
/// worked examples so the label boundaries are concrete, and an escalation to the stronger model
/// when the result is unusable or low-confidence. The speed is kept for the common case without
/// betting correctness on the weak model.
///
/// The destinations come from <c>IntentCatalog</c> - the workflows that actually exist and that
/// this caller may start - rather than from an enum in core. The router therefore knows nothing
/// about orders, incidents or documents, and a module that adds a workflow adds a route.
/// </summary>
public sealed class IntentRouter
{
    /// <summary>
    /// Below this, the fast model answer is re-checked by the reasoning model. Set from observed
    /// behaviour rather than theory: the small model tends to report either near-certainty or a
    /// visible hedge, and the hedges are where it is usually wrong.
    /// </summary>
    private const double EscalationThreshold = 0.6;

    private readonly IModelRouter _router;
    private readonly StructuredOutputService _structured;
    private readonly IntentCatalog _catalog;
    private readonly ILogger<IntentRouter> _logger;

    public IntentRouter(
        IModelRouter router,
        StructuredOutputService structured,
        IntentCatalog catalog,
        ILogger<IntentRouter> logger)
    {
        _router = router;
        _structured = structured;
        _catalog = catalog;
        _logger = logger;
    }

    public async Task<Result<IntentClassification>> ClassifyAsync(
        string request, CallerContext caller, CancellationToken cancellationToken)
    {
        var options = _catalog.OptionsFor(caller);

        if (options.Count == 0)
        {
            // No routable workflow this caller may start. Reported rather than defaulted: picking
            // something they cannot run would turn a routing answer into a permission error about
            // a workflow they never asked for.
            return Error.Forbidden(
                "intent.no_routable_workflow",
                "You do not have permission to start any workflow that can answer this.");
        }

        if (options.Count == 1)
        {
            // Nothing to choose between. Skipping the model here is not an optimisation so much as
            // avoiding a call whose only possible answers are the right one and a wrong one.
            return Result<IntentClassification>.Success(new IntentClassification
            {
                Workflow = options[0].Workflow,
                Confidence = 1,
                Entities = []
            });
        }

        var messages = BuildMessages(request, options);

        var fast = await _structured
            .GenerateAsync<IntentClassification>(
                _router.GetClient(ModelRole.Fast), messages, cancellationToken)
            .ConfigureAwait(false);

        if (Accept(fast, caller) is { } accepted && accepted.Confidence >= EscalationThreshold)
        {
            _logger.LogDebug(
                "Routed to {Workflow} by the fast model with confidence {Confidence}.",
                accepted.Workflow, accepted.Confidence);

            return Result<IntentClassification>.Success(accepted);
        }

        var reason = fast.IsSuccess
            ? $"confidence {fast.Value.Confidence:F2} below {EscalationThreshold:F2} or unusable workflow '{fast.Value.Workflow}'"
            : $"fast model failed ({fast.Error!.Code})";

        _logger.LogInformation("Escalating routing to the reasoning model: {Reason}.", reason);

        var strong = await _structured
            .GenerateAsync<IntentClassification>(
                _router.GetClient(ModelRole.Reasoning), messages, cancellationToken)
            .ConfigureAwait(false);

        if (Accept(strong, caller) is { } strongAccepted)
        {
            return Result<IntentClassification>.Success(strongAccepted);
        }

        // Both models failed to produce a usable destination. Rather than fail the request, fall
        // back to the default - general assistance where the caller has it, since it grants no
        // tools and makes no claim about what the user meant.
        var fallback = _catalog.DefaultFor(caller);

        if (fallback is null)
        {
            return Error.Forbidden(
                "intent.no_routable_workflow",
                "You do not have permission to start any workflow that can answer this.");
        }

        _logger.LogWarning("Routing failed on both models; defaulting to {Workflow}.", fallback);

        return Result<IntentClassification>.Success(new IntentClassification
        {
            Workflow = fallback,
            Confidence = 0,
            Entities = []
        });
    }

    /// <summary>
    /// Takes a model's answer only if it names a workflow this caller may actually be routed to.
    ///
    /// The check that makes routing safe. Model output is untrusted like any other: a workflow name
    /// it invented, or one belonging to a caller with different permissions, is not something to
    /// act on. A rejected answer escalates or falls back rather than running anything.
    /// </summary>
    private IntentClassification? Accept(
        Result<IntentClassification> result, CallerContext caller)
    {
        if (!result.IsSuccess)
        {
            return null;
        }

        var workflow = result.Value.Workflow?.Trim() ?? string.Empty;

        if (!_catalog.IsRoutable(workflow, caller))
        {
            _logger.LogInformation(
                "Discarded routing answer '{Workflow}': not a workflow this caller can be routed to.",
                workflow);

            return null;
        }

        result.Value.Workflow = workflow;
        return result.Value;
    }

    /// <summary>
    /// Builds the prompt from the catalog.
    ///
    /// Examples come from each workflow's own definition, because label boundaries are not
    /// self-evident from a name - "my login is failing" is an incident rather than research, and a
    /// small model needs to be shown that rather than told it. Keeping them on the definitions is
    /// what lets a module contribute a route without core being edited.
    /// </summary>
    private static List<ChatMessage> BuildMessages(
        string request, IReadOnlyList<IntentOption> options)
    {
        var prompt = new StringBuilder();

        prompt.AppendLine("You choose which workflow should answer a request.");
        prompt.AppendLine();
        prompt.AppendLine("Answer with one workflow name, exactly as written below. Never invent one.");
        prompt.AppendLine();
        prompt.AppendLine("Workflows:");

        foreach (var option in options)
        {
            prompt.AppendLine($"- {option.Workflow}: {option.Description}");
        }

        var examples = options
            .SelectMany(option => option.Examples.Select(example => (option.Workflow, example)))
            .ToList();

        if (examples.Count > 0)
        {
            prompt.AppendLine();
            prompt.AppendLine("Examples:");

            foreach (var (workflow, example) in examples)
            {
                prompt.AppendLine($"\"{example}\" -> {workflow}");
            }
        }

        prompt.AppendLine();
        prompt.AppendLine(
            "Extract any business codes mentioned (for example ORD-1001, CUST-1002, INC-77) exactly as written.");
        prompt.AppendLine("Report confidence honestly. A low confidence is more useful than a confident guess.");

        return
        [
            new ChatMessage(ChatRole.System, prompt.ToString()),
            new ChatMessage(ChatRole.User, request)
        ];
    }
}
