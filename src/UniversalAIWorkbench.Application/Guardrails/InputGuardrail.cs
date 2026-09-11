using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Guardrails;

/// <summary>
/// Deterministic input validation applied before any model call.
///
/// This is a resource and abuse control, not a prompt-injection detector. Injection is defended
/// structurally - untrusted content is never allowed to become an instruction, and authorization
/// happens outside the model - because pattern matching on adversarial text is defeatable and
/// must never be the thing standing between a request and a destructive action.
/// </summary>
public sealed class InputGuardrail
{
    private readonly IOptionsMonitor<SecurityOptions> _options;

    public InputGuardrail(IOptionsMonitor<SecurityOptions> options) => _options = options;

    public Result Validate(string message, IReadOnlyList<string> history)
    {
        var limits = _options.CurrentValue;

        if (string.IsNullOrWhiteSpace(message))
        {
            return Error.Validation("chat.empty_message", "The message must not be empty.");
        }

        var totalCharacters = message.Length + history.Sum(turn => turn.Length);
        if (totalCharacters > limits.MaxPromptCharacters)
        {
            // Rejecting is preferable to silently truncating: a truncated prompt produces an answer
            // to a question the user did not ask.
            return Error.Validation(
                "chat.prompt_too_large",
                $"The conversation exceeds the {limits.MaxPromptCharacters:N0} character limit. Start a new conversation or shorten the input.");
        }

        return Result.Success();
    }
}
