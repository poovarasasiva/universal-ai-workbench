using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace UniversalAIWorkbench.Infrastructure.Research;

/// <param name="Title">The document title, or an empty string. Never null, and always plain text.</param>
public sealed record ExtractedHtml(string Title, string Text, bool Truncated);

/// <summary>
/// Reduces an HTML page to readable text.
///
/// This is not a parser and does not try to be. What goes downstream is text for a model to read,
/// so the requirement is that the visible prose survives and that nothing which was never visible
/// gets promoted into it - not that the DOM is reconstructed faithfully.
///
/// An HTML library was considered and rejected. AngleSharp builds a full DOM, which is a large
/// dependency and a parser attack surface, to produce a string this manages with a handful of
/// regexes. If extraction quality ever becomes the thing limiting research results, that is the
/// point to revisit it - and a demonstrated requirement is exactly what would justify it.
///
/// Script and style content is removed rather than stripped of tags, which matters for more than
/// tidiness: a script block is full of text that reads like instructions, and it would otherwise
/// arrive in a prompt as though the page had said it. Same for HTML comments, which is where a
/// page hides text meant for an automated reader rather than a human one.
/// </summary>
public static partial class HtmlTextExtractor
{
    public static ExtractedHtml Extract(string html, int maxCharacters)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new ExtractedHtml(string.Empty, string.Empty, false);
        }

        var title = TryReadTitle(html);

        string working;

        try
        {
            // Order matters. Comments go first because a comment can contain an unbalanced tag
            // that would otherwise confuse the element patterns that follow.
            working = CommentPattern().Replace(html, " ");
            working = ScriptPattern().Replace(working, " ");
            working = StylePattern().Replace(working, " ");
            working = NonContentPattern().Replace(working, " ");
        }
        catch (RegexMatchTimeoutException)
        {
            // A page built to make the structural patterns backtrack. Rather than fail the fetch,
            // fall back to dropping every tag: the result is noisier - script bodies survive as
            // text - but it is bounded, and the caller still gets something from the source.
            //
            // Marked truncated because it is not the extraction the caller would otherwise have
            // got, and a research run should be able to see that a source was degraded.
            var stripped = Tidy(WebUtility.HtmlDecode(TagPattern().Replace(html, " ")));

            return new ExtractedHtml(
                title,
                stripped.Length > maxCharacters ? stripped[..maxCharacters] : stripped,
                Truncated: true);
        }

        // Block-level elements become newlines before tags are dropped. Without this a nav list
        // collapses into one run of words - "HomeAboutContact" - which embeds as nothing and reads
        // as gibberish.
        // These two cannot backtrack across the document - both match a single tag - so neither
        // needs the guard above.
        working = BlockBoundaryPattern().Replace(working, "\n");
        working = TagPattern().Replace(working, " ");
        working = WebUtility.HtmlDecode(working);

        var text = Tidy(working);
        var truncated = false;

        if (text.Length > maxCharacters)
        {
            // Cut at a paragraph boundary when one is near, so the tail is not half a sentence
            // that a model might complete on its own.
            var cut = text.LastIndexOf('\n', Math.Min(maxCharacters, text.Length - 1));
            text = cut > maxCharacters / 2 ? text[..cut] : text[..maxCharacters];
            truncated = true;
        }

        return new ExtractedHtml(title, text, truncated);
    }

    private static string TryReadTitle(string html)
    {
        Match match;

        try
        {
            match = TitlePattern().Match(html);
        }
        catch (RegexMatchTimeoutException)
        {
            // A missing title costs nothing: the URL identifies the source either way.
            return string.Empty;
        }

        if (!match.Success)
        {
            return string.Empty;
        }

        var title = WebUtility.HtmlDecode(TagPattern().Replace(match.Groups[1].Value, " "));
        title = WhitespacePattern().Replace(title, " ").Trim();

        // Bounded like everything else. A title is a field on a page, and a page can make it as
        // long as it likes.
        return title.Length > 200 ? title[..200] : title;
    }

    /// <summary>
    /// Collapses runs of whitespace, keeping paragraph breaks.
    ///
    /// Blank lines are worth preserving because they are where the chunker splits. Everything else
    /// is noise from the markup rather than from the writing.
    /// </summary>
    private static string Tidy(string text)
    {
        var builder = new StringBuilder(text.Length);
        var blankLines = 0;

        foreach (var line in text.Split('\n'))
        {
            var trimmed = WhitespacePattern().Replace(line, " ").Trim();

            if (trimmed.Length == 0)
            {
                blankLines++;
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(blankLines > 0 ? "\n\n" : "\n");
            }

            blankLines = 0;
            builder.Append(trimmed);
        }

        return builder.ToString();
    }

    // Every pattern that can scan across the document carries a match timeout.
    //
    // The lazy ".*?" forms are the reason. On a page with many unclosed <script> tags each one
    // scans the whole remainder looking for a closer that is not there, which is quadratic in the
    // page size - and the page size is chosen by the same party that chose the tags. Two MB of
    // that is enough to occupy a core. The timeout turns a crafted page into a degraded extraction
    // rather than a stall.
    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline, matchTimeoutMilliseconds: 2000)]
    private static partial Regex CommentPattern();

    [GeneratedRegex(
        "<script\\b[^>]*>.*?</script\\s*>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex ScriptPattern();

    [GeneratedRegex(
        "<style\\b[^>]*>.*?</style\\s*>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex StylePattern();

    /// <summary>
    /// Navigation, headers, footers and forms. Not content, and on most pages they are the
    /// majority of the words - which would otherwise dominate a chunk and push the article out of
    /// the extraction budget.
    ///
    /// head and title are here too. The title is read separately and returned as its own field, so
    /// leaving it in the body text would repeat it - and on a page whose head is unclosed, would
    /// drag the rest of the head in with it.
    /// </summary>
    [GeneratedRegex(
        "<(head|title|nav|header|footer|aside|form|noscript|svg|iframe|template)\\b[^>]*>.*?</\\1\\s*>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex NonContentPattern();

    [GeneratedRegex(
        "</?(p|div|br|li|tr|h[1-6]|section|article|blockquote|pre|td|th|ul|ol|table)\\b[^>]*>",
        RegexOptions.IgnoreCase)]
    private static partial Regex BlockBoundaryPattern();

    [GeneratedRegex(
        "<title\\b[^>]*>(.*?)</title\\s*>",
        RegexOptions.Singleline | RegexOptions.IgnoreCase,
        matchTimeoutMilliseconds: 2000)]
    private static partial Regex TitlePattern();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagPattern();

    [GeneratedRegex("[ \\t\\f\\v\\r\\u00A0\\u200B]+")]
    private static partial Regex WhitespacePattern();
}
