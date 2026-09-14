using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Chat;

/// <summary>One turn of conversation supplied by the caller.</summary>
/// <param name="Role">"user" or "assistant". A caller may not supply a system turn - system
/// instructions are owned by the application, not by the client.</param>
public sealed record ChatTurn(
    [property: Required] string Role,
    [property: Required] string Text);

public sealed record ChatRequest
{
    /// <summary>The current user message.</summary>
    [Required]
    public required string Message { get; init; }

    /// <summary>
    /// Prior turns, supplied by the caller and replayed to the model verbatim.
    ///
    /// Not compacted or summarised: the only bound is the input guardrail, which rejects the
    /// request once message plus history exceeds Security:MaxPromptCharacters rather than trimming
    /// it. Server-side conversation state is not implemented.
    /// </summary>
    public IReadOnlyList<ChatTurn> History { get; init; } = [];

    /// <summary>Optional override of the default model role, e.g. "Fast" for cheap classification.</summary>
    public string? ModelRole { get; init; }
}

/// <summary>
/// The platform response contract. Deliberately carries execution metadata and evidence,
/// never the model's internal reasoning.
/// </summary>
public sealed record ChatResult
{
    public required string Answer { get; init; }
    public required string CorrelationId { get; init; }
    public required string ModelId { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
    public required long DurationMs { get; init; }
}
