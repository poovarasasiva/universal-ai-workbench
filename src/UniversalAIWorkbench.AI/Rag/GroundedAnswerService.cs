using System.Diagnostics;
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

public sealed record GroundedAnswer
{
    public required string Answer { get; init; }
    public required IReadOnlyList<Citation> Citations { get; init; }
    public required string CorrelationId { get; init; }
    public required long DurationMs { get; init; }
    public required bool Grounded { get; init; }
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
            .RetrieveAsync(caller.TenantId, question, cancellationToken)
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
                Grounded = false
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
            CorrelationId = caller.CorrelationId,
            DurationMs = stopwatch.ElapsedMilliseconds,
            Grounded = cited.Count > 0,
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
            warnings.Add("The answer did not cite any of the retrieved sources.");
        }

        var cited = available
            .Where(citation => referenced.Contains(citation.Index))
            .ToList();

        return (cited, warnings);
    }

    [GeneratedRegex(@"\[(\d{1,2})\]", RegexOptions.CultureInvariant)]
    private static partial Regex CitationMarker();
}
