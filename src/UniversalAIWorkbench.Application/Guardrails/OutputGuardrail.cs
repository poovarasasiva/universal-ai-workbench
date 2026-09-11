using System.Text.RegularExpressions;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Guardrails;

/// <summary>
/// Checks a model answer before it is returned to a user.
///
/// This exists because of a failure observed in practice rather than in theory: a model too small
/// to support native tool calling emitted function-call JSON as ordinary prose, and without this
/// check that text was served to the caller as an answer.
///
/// That is the "improper output handling" failure - the model produced something structurally
/// wrong, the transport had no opinion about it, and the user received internal syntax dressed as
/// a response. The fix belongs here rather than in a prompt, because the model in question was
/// incapable of doing better regardless of what it was told.
/// </summary>
public static partial class OutputGuardrail
{
    /// <summary>Answers shorter than this are almost certainly a truncation or a stall.</summary>
    private const int MinimumUsefulLength = 2;

    public static Result<string> Validate(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer) || answer.Trim().Length < MinimumUsefulLength)
        {
            return Error.Dependency(
                "output.empty", "The model returned no usable content. Please retry.");
        }

        if (LooksLikeLeakedToolCall(answer))
        {
            // Reported as a dependency failure rather than passed through: the model is emitting
            // protocol syntax, which means it does not support tool calling on this deployment.
            // A caller gets a clear failure instead of a confusing non-answer.
            return Error.Dependency(
                "output.tool_call_leaked",
                "The model emitted tool-call syntax instead of an answer, which usually means the "
                + "configured model does not support tool calling. Check AI:Models configuration.");
        }

        return Result<string>.Success(answer);
    }

    /// <summary>
    /// Detects raw function-call syntax in prose.
    ///
    /// Deliberately narrow. It requires the structural markers a leaked call has - a type or name
    /// field next to a function or parameters field - so that an answer legitimately discussing
    /// JSON, or quoting a tool result, is not rejected. A guardrail that fires on ordinary content
    /// gets disabled, and then it protects nothing.
    /// </summary>
    private static bool LooksLikeLeakedToolCall(string answer)
    {
        // Cheap pre-filter before the regex. It checks only for a brace, because tool-call syntax
        // comes in more than one shape: some providers emit {"type":"function","function":{...}}
        // and others {"name":"...","arguments":{...}}. Requiring the word "function" here would
        // miss the second form entirely.
        if (!answer.Contains('{'))
        {
            return false;
        }

        return LeakedToolCallPattern().IsMatch(answer);
    }

    [GeneratedRegex(
        """\{\s*"(?:type|name)"\s*:\s*"[^"]*"\s*,\s*"(?:function|parameters|arguments)"\s*:""",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LeakedToolCallPattern();
}
