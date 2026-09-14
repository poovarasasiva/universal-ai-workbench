using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Application.Chat;

/// <summary>
/// Chooses which past turns travel with the next request.
///
/// A thread grows without limit; a model's context does not. Replaying everything eventually costs
/// more than it helps, and before that it hits the input guardrail - which refuses the request
/// rather than trimming it, so an unbounded thread becomes an unusable one.
///
/// The rule is deliberately dull: keep the most recent whole turns that fit. No summarisation,
/// because summarising history with a model means an extra call on every request and a thread
/// whose earlier content quietly changes meaning over time. Dropping the oldest turns is lossy in
/// a way the user can predict; a rewritten summary is lossy in a way they cannot.
/// </summary>
public static class ConversationCompactor
{
    /// <param name="turns">The full thread, oldest first.</param>
    /// <param name="maxCharacters">Budget for the history alone, excluding the new message.</param>
    /// <param name="maxTurns">Hard cap on turn count, whatever the budget allows.</param>
    /// <returns>The turns to replay, oldest first. May be empty.</returns>
    public static IReadOnlyList<ConversationMessage> Select(
        IReadOnlyList<ConversationMessage> turns,
        int maxCharacters,
        int maxTurns)
    {
        if (turns.Count == 0 || maxCharacters <= 0 || maxTurns <= 0)
        {
            return [];
        }

        var kept = new List<ConversationMessage>();
        var used = 0;

        // Walk backwards: recency is what matters, so the budget is spent on the newest turns
        // first and the oldest are the ones that fall off.
        for (var index = turns.Count - 1; index >= 0 && kept.Count < maxTurns; index--)
        {
            var turn = turns[index];

            // A turn is kept whole or not at all. Half a message is worse than no message: the
            // model reads a truncated question as the whole question.
            if (used + turn.Text.Length > maxCharacters)
            {
                break;
            }

            used += turn.Text.Length;
            kept.Add(turn);
        }

        kept.Reverse();

        // An assistant turn whose question was dropped reads as an answer to whatever came before
        // it. Drop it too rather than leave the model to guess what was asked.
        while (kept.Count > 0 && kept[0].Role == ConversationRole.Assistant)
        {
            kept.RemoveAt(0);
        }

        return kept;
    }

    /// <summary>
    /// A title for a new thread, taken from its opening message.
    ///
    /// Derived rather than asked for: a prompt for a title before the first answer is friction,
    /// and a thread with no title is one nobody can find again.
    /// </summary>
    public static string TitleFrom(string message, int maxLength = 60)
    {
        var text = message.Trim();

        // Newlines become spaces so a pasted block does not turn into a one-word title.
        text = string.Join(' ', text.Split(
            ['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        if (text.Length <= maxLength)
        {
            return text.Length == 0 ? "New conversation" : text;
        }

        // Cut at a word boundary when there is one reasonably near the limit, so the title does
        // not end mid-word.
        var cut = text.LastIndexOf(' ', maxLength - 1);
        var end = cut > maxLength / 2 ? cut : maxLength - 1;

        return text[..end].TrimEnd() + "…";
    }
}
