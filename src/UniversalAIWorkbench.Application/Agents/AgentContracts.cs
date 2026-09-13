using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// Intents the orchestrator can route to. A closed set rather than free text: the router output is
/// used to select a workflow, and a workflow name the model invented is not something to act on.
/// </summary>
public enum RequestIntent
{
    /// <summary>General question needing no tools or retrieval.</summary>
    GeneralQuestion = 0,

    /// <summary>A question about a specific order or shipment.</summary>
    OrderStatus = 1,

    /// <summary>Investigating a failure, outage or incident.</summary>
    IncidentInvestigation = 2,

    /// <summary>A question about a customer and their history.</summary>
    CustomerInvestigation = 3,

    /// <summary>A question answerable from indexed policies and documents.</summary>
    KnowledgeQuestion = 4,

    /// <summary>Open-ended research requiring multiple sources.</summary>
    DeepResearch = 5,

    /// <summary>Analysis over operational or business data.</summary>
    DataAnalysis = 6
}

/// <summary>Orchestrator routing decision.</summary>
public sealed class IntentClassification
{
    [Description("The single best-matching intent for the request.")]
    public RequestIntent Intent { get; set; }

    /// <summary>
    /// Self-reported confidence. Treated as a weak signal only: a small model is poorly calibrated
    /// and will happily report high confidence for a wrong label, so this informs logging and
    /// fallback rather than gating any action.
    /// </summary>
    [Description("Confidence between 0 and 1.")]
    [Range(0.0, 1.0)]
    public double Confidence { get; set; }

    /// <summary>Business identifiers found in the request, e.g. ORD-1001 or CUST-1002.</summary>
    [Description("Any order, customer or incident codes mentioned, verbatim.")]
    public List<string> Entities { get; set; } = [];
}

/// <summary>Structured analysis produced by the analysis agent.</summary>
public sealed class IncidentAnalysis
{
    [Required]
    [Description("One or two sentences describing what happened.")]
    [StringLength(1000, MinimumLength = 10)]
    public string Summary { get; set; } = string.Empty;

    /// <summary>
    /// Whether the evidence actually supports a conclusion. An explicit "undetermined" is a valid
    /// and useful analytical result; a fabricated cause is not.
    ///
    /// Modelled as a boolean plus a string rather than a nullable string for two reasons. It is
    /// unambiguous for the model - emitting `false` is easier to get right than emitting `null` -
    /// and it keeps the generated schema free of `["string","null"]` union types, which not every
    /// provider constrained-decoding implementation accepts.
    /// </summary>
    [Description("True only if the evidence supports a specific root cause.")]
    public bool RootCauseEstablished { get; set; }

    /// <summary>
    /// Deliberately carries no StringLength attribute, unlike every other string here.
    ///
    /// It is the one field that is legitimately empty - when no cause was established - so it
    /// cannot declare a minimum length. And a maximum without a minimum is precisely the schema
    /// Ollama refuses to compile into a grammar, which silently drops the whole call back to
    /// unconstrained generation. MinimumLength = 0 does not help: the schema generator omits a
    /// zero minimum, producing the rejected shape again.
    ///
    /// Length is bounded anyway, by the output ceiling the structured output service applies to
    /// every call. That bound is deterministic code rather than an annotation, which is where a
    /// limit on model output belongs.
    /// </summary>
    [Description("The most likely root cause. Empty when rootCauseEstablished is false.")]
    public string RootCause { get; set; } = string.Empty;

    [Description("Specific facts drawn from the evidence, each traceable to a source.")]
    public List<EvidenceItem> Evidence { get; set; } = [];

    [Description("Concrete recommended actions, most important first.")]
    public List<string> RecommendedActions { get; set; } = [];

    [Description("Confidence in the root cause between 0 and 1.")]
    [Range(0.0, 1.0)]
    public double Confidence { get; set; }
}

public sealed class EvidenceItem
{
    [Required]
    [Description("The factual observation.")]
    [StringLength(1000, MinimumLength = 3)]
    public string Fact { get; set; } = string.Empty;

    [Required]
    [Description("Where this came from: a tool name, or a source marker such as [1].")]
    [StringLength(200, MinimumLength = 1)]
    public string Source { get; set; } = string.Empty;
}

/// <summary>
/// Validation agent verdict. Produced by a separate pass rather than trusting the analysis agent
/// to grade itself, because a model asked to check its own answer tends to confirm it.
/// </summary>
public sealed class ValidationVerdict
{
    [Description("True only if every claim is supported by the supplied evidence.")]
    public bool Grounded { get; set; }

    [Description("Claims that are not supported by the evidence.")]
    public List<string> UnsupportedClaims { get; set; } = [];

    [Description("Whether the conclusion is strong enough to act on without a human review.")]
    public bool SafeToAct { get; set; }

    [Required]
    [Description("Brief justification for the verdict.")]
    [StringLength(1000, MinimumLength = 1)]
    public string Reasoning { get; set; } = string.Empty;
}
