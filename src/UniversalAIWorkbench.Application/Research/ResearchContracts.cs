using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Research;

/// <summary>
/// How a question gets broken into searchable pieces.
///
/// Planning is a separate model call rather than something the search step improvises, because the
/// sub-questions determine what the run costs: each one is a search plus up to several fetches
/// plus a model call per source. Making them explicit means the count is bounded by configuration
/// and visible in the step trail, rather than emerging from however many times an agent decided to
/// call a tool.
/// </summary>
public sealed class ResearchPlan
{
    [Required]
    [Description("A one-sentence statement of what the research needs to establish.")]
    [StringLength(500, MinimumLength = 5)]
    public string Objective { get; set; } = string.Empty;

    /// <summary>
    /// Search queries, not questions. A search engine matches phrases, so "PostgreSQL connection
    /// pool exhaustion symptoms" retrieves where "What are the symptoms of connection pool
    /// exhaustion in PostgreSQL?" does less well.
    ///
    /// Required for the same reason as SourceAssessment.Relevant: a property the schema does not
    /// list is one a small model leaves out. When that happened here the list came back empty and
    /// the fallback searched for the raw question - which works, but quietly discards the whole
    /// point of having a planning step.
    /// </summary>
    [Required]
    [Description("Two to four short search queries covering different aspects of the question.")]
    public List<string> SearchQueries { get; set; } = [];
}

/// <summary>
/// What one source turned out to contain.
///
/// Each source is read on its own, in its own model call, rather than concatenating every page
/// into one prompt. Three reasons: a single page cannot crowd the others out of the context
/// window, a finding stays attached to the source it came from instead of being merged into an
/// undifferentiated block, and a page carrying injected instructions is confined to the one call
/// whose output is a structured summary - it never gets to speak in the synthesis prompt directly.
/// </summary>
public sealed class SourceAssessment
{
    /// <summary>
    /// Required, and that word is doing real work here.
    ///
    /// Without it the generated schema does not list this property, and a small model simply does
    /// not emit it - qwen2.5:1.5b returned an excellent summary of the Wikipedia article on
    /// connection pools and no "relevant" field at all. Absent deserialised to false, the source
    /// was discarded, and the run reported that it had read a source which did not address the
    /// question. Nothing had misjudged anything; the field was never answered.
    /// </summary>
    [Required]
    [Description("True only if this page actually addresses the question.")]
    public bool Relevant { get; set; }

    /// <summary>
    /// 1500 rather than 2000, and the exact number matters for a reason that has nothing to do
    /// with summaries.
    ///
    /// Ollama refuses to compile a schema carrying "maxLength": 2000 into a grammar - measured,
    /// reproducible across a restart, and specific to that value: 1999 and 2001 both compile. When
    /// it refuses, structured output falls back to prompt-based JSON with nothing said, and the
    /// unconstrained model then emitted keyFindings in a shape that would not deserialize. Every
    /// source read in a research run failed, naming a field that was not the problem.
    ///
    /// 1500 is also the better bound on its own terms: three sentences is nowhere near 2000
    /// characters, and a summary that long is a sign the step did not summarise.
    ///
    /// SchemaCompilationEvals asks the provider directly whether each contract compiles, so a
    /// future contract that trips this - by this cause or another - fails a test rather than
    /// degrading quietly.
    /// </summary>
    [Required]
    [Description("What this page says about the question, in two or three sentences.")]
    [StringLength(1500, MinimumLength = 1)]
    public string Summary { get; set; } = string.Empty;

    [Required]
    [Description("Specific factual claims from this page, each one a complete sentence.")]
    public List<string> KeyFindings { get; set; } = [];
}

/// <summary>
/// The final answer, assembled from the per-source assessments.
///
/// The synthesis model never sees raw page text - only the structured assessments. So the worst a
/// hostile page can do by this stage is contribute a misleading finding attributed to itself,
/// which is an ordinary sourcing problem a reader can check, rather than an instruction in the
/// prompt that produced the answer.
/// </summary>
public sealed class ResearchSynthesis
{
    [Required]
    [Description("The answer to the question, citing sources as [1], [2] and so on.")]
    [StringLength(6000, MinimumLength = 20)]
    public string Answer { get; set; } = string.Empty;

    [Required]
    [Description("Points where the sources disagree, or where the evidence is thin.")]
    public List<string> Caveats { get; set; } = [];

    /// <summary>
    /// Self-reported, and treated as a weak signal. It is reported alongside the source count
    /// rather than instead of it, because "how sure the model says it is" and "how much was
    /// actually read" are different things and a reader needs both.
    /// </summary>
    [Required]
    [Description("Confidence in the answer between 0 and 1, based on how well the sources agree.")]
    [Range(0.0, 1.0)]
    public double Confidence { get; set; }
}
