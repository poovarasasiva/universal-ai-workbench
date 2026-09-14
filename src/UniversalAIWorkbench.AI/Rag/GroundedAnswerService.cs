using System.Diagnostics;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Prompts;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Rag;

/// <summary>
/// How well an answer is tied to the knowledge base.
///
/// Three states, because a boolean collapsed two situations that need opposite reactions from a
/// reader - and did so on a real question. Asked "what is SOLID?", with a 297,000-character
/// handbook on exactly that indexed, retrieval returned five good passages, the model answered
/// from them in the document's own words, and the UI said "no supporting evidence" because the
/// model had not written "[1]". That is the same message shown when the knowledge base genuinely
/// contains nothing, which is a very different fact.
/// </summary>
/// <remarks>
/// Serialised as a name rather than a number. The converter is on the type instead of configured
/// globally, because a global change would alter every other enum on the wire at once - and the
/// client already reads several of those as the numbers they currently are.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<Grounding>))]
public enum Grounding
{
    /// <summary>
    /// Nothing cleared the relevance threshold, so no model was asked. There is no answer to
    /// trust, and the response says so.
    /// </summary>
    NoEvidence = 0,

    /// <summary>
    /// Evidence was retrieved and supplied, and the answer did not mark which passage supports
    /// which claim.
    ///
    /// The answer is very likely drawn from those passages - it was all the model was given - but
    /// no individual sentence can be checked against a source. The consulted passages are returned
    /// so a reader can verify for themselves, clearly labelled as consulted rather than cited.
    /// </summary>
    Uncited = 1,

    /// <summary>The answer cites sources that were actually supplied. Checkable claim by claim.</summary>
    Cited = 2,
}

public sealed record GroundedAnswer
{
    public required string Answer { get; init; }

    /// <summary>Sources the answer cited. Empty unless <see cref="Grounding"/> is Cited.</summary>
    public required IReadOnlyList<Citation> Citations { get; init; }

    /// <summary>
    /// Passages that were retrieved and given to the model but not cited by it.
    ///
    /// Populated only for Uncited. Returning them is the difference between "we found nothing" and
    /// "we found this and cannot tell you which sentence used it" - and the second is a far more
    /// useful thing to be told.
    /// </summary>
    public IReadOnlyList<Citation> Consulted { get; init; } = [];

    public required string CorrelationId { get; init; }
    public required long DurationMs { get; init; }

    public required Grounding Grounding { get; init; }

    /// <summary>
    /// True only when the answer cites supplied sources.
    ///
    /// Kept deliberately strict: an uncited answer is not grounded in the sense a reader means by
    /// the word, even though evidence existed. Grounding carries the fuller picture.
    /// </summary>
    public bool Grounded => Grounding == Grounding.Cited;

    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>
/// Answers a question strictly from retrieved evidence.
///
/// Two rules define this path. If retrieval returns nothing above threshold, the model is never
/// asked - there is nothing for it to be faithful to, and asking anyway is how an unsupported
/// answer gets produced with a confident tone. And every citation the model emits is checked
/// against the sources actually supplied, because a fabricated citation is more damaging than no
/// citation: it converts a guess into something that looks verified.
/// </summary>
public sealed partial class GroundedAnswerService
{
    private readonly Retriever _retriever;
    private readonly IModelRouter _router;
    private readonly ILogger<GroundedAnswerService> _logger;

    public GroundedAnswerService(
        Retriever retriever, IModelRouter router, ILogger<GroundedAnswerService> logger)
    {
        _retriever = retriever;
        _router = router;
        _logger = logger;
    }

    public async Task<Result<GroundedAnswer>> AnswerAsync(
        string question, CallerContext caller, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(question))
        {
            return Error.Validation("rag.empty_question", "The question must not be empty.");
        }

        var stopwatch = Stopwatch.StartNew();

        var grounding = await _retriever
            .RetrieveAsync(caller.TenantId, question, caller.Roles, cancellationToken)
            .ConfigureAwait(false);

        if (!grounding.HasEvidence)
        {
            stopwatch.Stop();

            // A refusal produced without calling the model at all. This is the correct answer when
            // the knowledge base does not cover the question.
            return Result<GroundedAnswer>.Success(new GroundedAnswer
            {
                Answer =
                    "I do not have enough verified information in the knowledge base to answer this. "
                    + "Try rephrasing, or add the relevant document.",
                Citations = [],
                CorrelationId = caller.CorrelationId,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Grounding = Grounding.NoEvidence
            });
        }

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemPrompts.GroundedAnswer),
            new(ChatRole.User, $"{grounding.Context}\n\nQuestion: {question}")
        };

        var client = _router.GetClient(ModelRole.Chat);

        var response = await client
            .GetResponseAsync(messages, new ChatOptions { Temperature = 0.1f }, cancellationToken)
            .ConfigureAwait(false);

        stopwatch.Stop();

        var answer = response.Text;
        if (string.IsNullOrWhiteSpace(answer))
        {
            return Error.Dependency("rag.empty_completion", "The model returned no content. Please retry.");
        }

        var (cited, warnings) = ValidateCitations(answer, grounding.Citations);

        return Result<GroundedAnswer>.Success(new GroundedAnswer
        {
            Answer = answer,
            // Only sources the answer actually cites are returned. Listing every retrieved chunk
            // would imply the answer rests on evidence it never used.
            Citations = cited,

            // Only when the model cited nothing. Where it did cite, the uncited remainder is
            // retrieved-but-unused, and listing that would imply the answer rests on evidence it
            // never touched.
            Consulted = cited.Count == 0 ? grounding.Citations : [],

            CorrelationId = caller.CorrelationId,
            DurationMs = stopwatch.ElapsedMilliseconds,
            Grounding = cited.Count > 0 ? Grounding.Cited : Grounding.Uncited,
            Warnings = warnings
        });
    }

    /// <summary>
    /// Checks that every [n] marker in the answer refers to a source that was actually supplied,
    /// and reports markers that do not.
    /// </summary>
    private (IReadOnlyList<Citation> Cited, IReadOnlyList<string> Warnings) ValidateCitations(
        string answer, IReadOnlyList<Citation> available)
    {
        var referenced = new HashSet<int>();
        var invalid = new HashSet<int>();

        foreach (Match match in CitationMarker().Matches(answer))
        {
            if (!int.TryParse(match.Groups[1].Value, out var index))
            {
                continue;
            }

            if (available.Any(citation => citation.Index == index))
            {
                referenced.Add(index);
            }
            else
            {
                invalid.Add(index);
            }
        }

        var warnings = new List<string>();

        if (invalid.Count > 0)
        {
            // Surfaced rather than silently dropped: a model inventing source numbers is a signal
            // about the model, and the user is entitled to know the answer is less solid.
            _logger.LogWarning(
                "The answer cited {Count} source marker(s) that were not supplied: {Markers}.",
                invalid.Count, string.Join(", ", invalid.Order()));

            warnings.Add(
                "The answer referenced sources that were not provided to it; treat those claims as unverified.");
        }

        if (referenced.Count == 0)
        {
            // Wording matters here. The old text read as "there was no evidence", which is what
            // the UI then told the user - while five relevant passages sat in the response object.
            warnings.Add(
                "The answer did not mark which source supports which claim. The passages it was "
                + "given are listed below so you can check it yourself.");
        }

        var cited = available
            .Where(citation => referenced.Contains(citation.Index))
            .ToList();

        return (cited, warnings);
    }

    [GeneratedRegex(@"\[(\d{1,2})\]", RegexOptions.CultureInvariant)]
    private static partial Regex CitationMarker();
}
