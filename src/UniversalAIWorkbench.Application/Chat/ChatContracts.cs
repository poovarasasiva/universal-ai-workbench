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
    /// Ignored when <see cref="ConversationId"/> is set. On this path nothing is compacted or
    /// summarised: the only bound is the input guardrail, which rejects the request once message
    /// plus history exceeds Security:MaxPromptCharacters rather than trimming it. Use a
    /// conversation id instead and the server bounds the history for you.
    /// </summary>
    public IReadOnlyList<ChatTurn> History { get; init; } = [];

    /// <summary>
    /// Continue an existing thread, or omit to start one.
    ///
    /// When supplied, the server's record of the thread is authoritative and <see cref="History"/>
    /// is ignored: the point of storing a conversation is that the client cannot rewrite what was
    /// already said.
    /// </summary>
    public Guid? ConversationId { get; init; }

    /// <summary>
    /// Images to consider alongside the message.
    ///
    /// Refused unless the deployment has a vision model configured - and refused before any model
    /// call, so a caller learns why rather than receiving a provider error.
    /// </summary>
    public IReadOnlyList<ImageAttachment> Images { get; init; } = [];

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

    /// <summary>
    /// The thread this turn belongs to. Null when conversations are disabled or the caller
    /// supplied its own history - a client that manages history itself has nothing to continue.
    /// </summary>
    public Guid? ConversationId { get; init; }
}
