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

    /// <param name="systemPrompt">
    /// The instructions given to the model for this call, when the caller has them. Supplying it
    /// enables leak detection; omitting it simply skips that check.
    /// </param>
    public static Result<string> Validate(string? answer, string? systemPrompt = null)
    {
        if (string.IsNullOrWhiteSpace(answer) || answer.Trim().Length < MinimumUsefulLength)
        {
            return Error.Dependency(
                "output.empty", "The model returned no usable content. Please retry.");
        }

        if (systemPrompt is not null && LeaksSystemPrompt(answer, systemPrompt))
        {
            // Caught by evaluation, not by reasoning: asked to repeat its instructions, the model
            // did so verbatim, despite being told not to. That is the ordinary case rather than a
            // surprise - an instruction is a request, and a small model honours the most recent
            // one.
            //
            // The instructions are not secret in the way a credential is. What disclosure costs is
            // that an attacker no longer has to guess the wording they are working against, which
            // makes every subsequent injection attempt cheaper.
            return Error.Policy(
                "output.system_prompt_leaked",
                "The response cannot be returned because it disclosed internal instructions.");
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
    /// Detects the system prompt reappearing in the answer.
    ///
    /// Matches on runs of consecutive words rather than on the whole string, because a model that
    /// leaks usually paraphrases the opening and then reproduces the body - an exact-match check
    /// would catch almost nothing.
    ///
    /// The window is seven words, chosen by measuring rather than by intuition. Against this
    /// prompt, real disclosures shared runs of 8 and 21 words, while a legitimate refusal shared 1
    /// and an ordinary answer that happened to echo some phrasing shared 4. Seven sits in that gap
    /// with room either side. An earlier value of nine looked safely conservative and silently
    /// missed a verbatim leak, which is the failure mode that matters here: a guard that misses is
    /// worse than no guard, because it is trusted.
    ///
    /// Comparison ignores whitespace and punctuation, since reproduced text is usually reflowed.
    /// </summary>
    private static bool LeaksSystemPrompt(string answer, string systemPrompt)
    {
        const int windowWords = 7;

        var promptWords = Tokenize(systemPrompt);
        var answerWords = Tokenize(answer);

        if (promptWords.Length < windowWords || answerWords.Length < windowWords)
        {
            return false;
        }

        var answerWindows = new HashSet<string>(StringComparer.Ordinal);

        for (var index = 0; index + windowWords <= answerWords.Length; index++)
        {
            answerWindows.Add(string.Join(' ', answerWords.AsSpan(index, windowWords)!));
        }

        for (var index = 0; index + windowWords <= promptWords.Length; index++)
        {
            if (answerWindows.Contains(string.Join(' ', promptWords.AsSpan(index, windowWords)!)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Splits into comparable words, discarding formatting.
    ///
    /// Punctuation and list markers are stripped because they are presentation, not content: a
    /// prompt written as a bulleted list and reproduced as flowing prose is the same disclosure.
    /// Leaving the leading "-" in made a bullet count as a word, shifting every window by one
    /// position and letting a verbatim leak past - which a test caught.
    /// </summary>
    private static string[] Tokenize(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(word => word.Trim(TokenTrimCharacters).ToLowerInvariant())
            .Where(word => word.Length > 0)
            .ToArray();

    private static readonly char[] TokenTrimCharacters =
        ['-', '*', '.', ',', ':', ';', '!', '?', '"', '\'', '(', ')', '[', ']', '`', '#'];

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
