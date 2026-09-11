using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.AI.Structured;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Agents;

/// <summary>
/// Classifies a request into a routable intent.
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
    private readonly ILogger<IntentRouter> _logger;

    public IntentRouter(
        IModelRouter router, StructuredOutputService structured, ILogger<IntentRouter> logger)
    {
        _router = router;
        _structured = structured;
        _logger = logger;
    }

    public async Task<Result<IntentClassification>> ClassifyAsync(
        string request, CancellationToken cancellationToken)
    {
        var messages = BuildMessages(request);

        var fast = await _structured
            .GenerateAsync<IntentClassification>(
                _router.GetClient(ModelRole.Fast), messages, cancellationToken)
            .ConfigureAwait(false);

        if (fast.IsSuccess && fast.Value.Confidence >= EscalationThreshold)
        {
            _logger.LogDebug(
                "Intent {Intent} classified by the fast model with confidence {Confidence}.",
                fast.Value.Intent, fast.Value.Confidence);

            return fast;
        }

        var reason = fast.IsSuccess
            ? $"confidence {fast.Value.Confidence:F2} below {EscalationThreshold:F2}"
            : $"fast model failed ({fast.Error!.Code})";

        _logger.LogInformation("Escalating intent classification to the reasoning model: {Reason}.", reason);

        var strong = await _structured
            .GenerateAsync<IntentClassification>(
                _router.GetClient(ModelRole.Reasoning), messages, cancellationToken)
            .ConfigureAwait(false);

        if (strong.IsSuccess)
        {
            return strong;
        }

        // Both models failed to produce a usable classification. Rather than fail the request,
        // fall back to the most capable general path: a general question does the least harm,
        // since it grants no tools and makes no claim about what the user meant.
        _logger.LogWarning(
            "Intent classification failed on both models; defaulting to GeneralQuestion.");

        return Result<IntentClassification>.Success(new IntentClassification
        {
            Intent = RequestIntent.GeneralQuestion,
            Confidence = 0,
            Entities = []
        });
    }

    /// <summary>
    /// Few-shot examples are included because label boundaries are not self-evident from names
    /// alone - "my login is failing" is an incident, not research, and a small model needs to be
    /// shown that rather than told it.
    /// </summary>
    private static List<ChatMessage> BuildMessages(string request) =>
    [
        new(ChatRole.System,
            """
            You classify a support request into exactly one intent.

            Intents:
            - GeneralQuestion: chit-chat or a general question needing no company data.
            - OrderStatus: about a specific order, shipment, delivery or tracking.
            - IncidentInvestigation: something is broken, failing, erroring or degraded.
            - CustomerInvestigation: about a customer account, profile or their history.
            - KnowledgeQuestion: answerable from internal policy or documentation.
            - DeepResearch: open-ended research needing external sources.
            - DataAnalysis: aggregate analysis over business or operational data.

            Extract any order codes (ORD-), customer codes (CUST-) or incident codes (INC-)
            exactly as written.

            Examples:
            "Where is my package?" -> OrderStatus, confidence 0.95, entities []
            "What is the status of ORD-1001?" -> OrderStatus, confidence 0.99, entities ["ORD-1001"]
            "My login is failing with 401 errors" -> IncidentInvestigation, confidence 0.9, entities []
            "Why did Acme connection fail yesterday?" -> IncidentInvestigation, confidence 0.9, entities []
            "What is our certificate rotation policy?" -> KnowledgeQuestion, confidence 0.9, entities []
            "Tell me about customer CUST-1002" -> CustomerInvestigation, confidence 0.95, entities ["CUST-1002"]
            "Which customers had repeated failures?" -> DataAnalysis, confidence 0.85, entities []
            "Research current MCP security practices" -> DeepResearch, confidence 0.9, entities []
            "Thanks, that is helpful" -> GeneralQuestion, confidence 0.95, entities []

            Report confidence honestly. A low confidence is more useful than a confident guess.
            """),
        new(ChatRole.User, request)
    ];
}
