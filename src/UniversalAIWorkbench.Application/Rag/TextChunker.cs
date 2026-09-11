using System.Text;

namespace UniversalAIWorkbench.Application.Rag;

/// <summary>
/// Splits text into overlapping, boundary-aware chunks.
///
/// The split prefers paragraph, then sentence, then word boundaries before falling back to a hard
/// cut. Chunking mid-sentence is the single cheapest way to ruin retrieval quality: the fragment
/// embeds poorly and, when it is retrieved, it is quoted to the user as a mangled citation.
///
/// Overlap exists so a fact sitting on a chunk boundary is fully present in at least one chunk.
/// </summary>
public static class TextChunker
{
    public static IReadOnlyList<string> Split(string text, int chunkSize, int overlap)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkSize, 64);
        ArgumentOutOfRangeException.ThrowIfNegative(overlap);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(overlap, chunkSize);

        var normalised = Normalise(text);
        if (normalised.Length == 0)
        {
            return [];
        }

        if (normalised.Length <= chunkSize)
        {
            return [normalised];
        }

        var chunks = new List<string>();
        var position = 0;

        while (position < normalised.Length)
        {
            var remaining = normalised.Length - position;

            if (remaining <= chunkSize)
            {
                chunks.Add(normalised[position..].Trim());
                break;
            }

            var end = FindBoundary(normalised, position, position + chunkSize);
            chunks.Add(normalised[position..end].Trim());

            // Advance by at least one character even in pathological input, so this cannot loop.
            var next = end - overlap;
            position = next > position ? next : end;
        }

        return chunks.Where(chunk => chunk.Length > 0).ToList();
    }

    /// <summary>
    /// Looks backwards from the ideal end for the best available boundary, preferring the largest
    /// semantic unit. The search window is bounded so a text with no boundaries still makes
    /// progress rather than collapsing to tiny chunks.
    /// </summary>
    private static int FindBoundary(string text, int start, int idealEnd)
    {
        var minimumEnd = start + ((idealEnd - start) / 2);

        var paragraph = text.LastIndexOf("\n\n", idealEnd - 1, idealEnd - start, StringComparison.Ordinal);
        if (paragraph > minimumEnd)
        {
            return paragraph + 2;
        }

        for (var index = idealEnd - 1; index > minimumEnd; index--)
        {
            if (IsSentenceEnd(text, index))
            {
                return index + 1;
            }
        }

        var space = text.LastIndexOf(' ', idealEnd - 1, idealEnd - start);
        return space > minimumEnd ? space + 1 : idealEnd;
    }

    private static bool IsSentenceEnd(string text, int index)
    {
        if (text[index] is not ('.' or '!' or '?'))
        {
            return false;
        }

        // Requires following whitespace so decimals and abbreviations do not split a sentence.
        return index + 1 < text.Length && char.IsWhiteSpace(text[index + 1]);
    }

    /// <summary>
    /// Collapses runs of whitespace while preserving paragraph breaks, so extraction artefacts from
    /// PDFs do not consume the chunk budget with blank space.
    /// </summary>
    private static string Normalise(string text)
    {
        var builder = new StringBuilder(text.Length);
        var newlineRun = 0;
        var spaceRun = false;

        foreach (var character in text.Replace("\r\n", "\n").Replace('\r', '\n'))
        {
            if (character == '\n')
            {
                newlineRun++;
                spaceRun = false;
                continue;
            }

            if (newlineRun > 0)
            {
                builder.Append(newlineRun >= 2 ? "\n\n" : "\n");
                newlineRun = 0;
            }

            if (char.IsWhiteSpace(character))
            {
                if (!spaceRun && builder.Length > 0)
                {
                    builder.Append(' ');
                    spaceRun = true;
                }

                continue;
            }

            spaceRun = false;
            builder.Append(character);
        }

        return builder.ToString().Trim();
    }
}
