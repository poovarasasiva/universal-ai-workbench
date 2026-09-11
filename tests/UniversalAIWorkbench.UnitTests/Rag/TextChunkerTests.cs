using FluentAssertions;
using UniversalAIWorkbench.Application.Rag;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Rag;

public class TextChunkerTests
{
    [Fact]
    public void ReturnsASingleChunk_WhenTextFitsWithinTheChunkSize()
    {
        var chunks = TextChunker.Split("A short policy statement.", chunkSize: 1000, overlap: 100);

        chunks.Should().ContainSingle();
    }

    [Fact]
    public void ReturnsNothing_ForEmptyOrWhitespaceInput()
    {
        TextChunker.Split("   \n\n  ", chunkSize: 256, overlap: 32).Should().BeEmpty();
    }

    [Fact]
    public void PrefersSentenceBoundaries_OverCuttingMidSentence()
    {
        // A chunk ending mid-sentence embeds poorly and is quoted back to the user as a mangled
        // citation, so the boundary choice is a retrieval-quality decision, not cosmetic.
        var text = string.Join(" ", Enumerable.Repeat("This is a complete sentence about policy.", 20));

        var chunks = TextChunker.Split(text, chunkSize: 200, overlap: 20);

        chunks.Should().HaveCountGreaterThan(1);
        chunks.SkipLast(1).Should().OnlyContain(chunk => chunk.EndsWith('.'));
    }

    [Fact]
    public void OverlapsChunks_SoBoundarySpanningFactsSurviveInOneChunk()
    {
        var text = string.Join(" ", Enumerable.Range(0, 200).Select(index => $"word{index}"));

        var chunks = TextChunker.Split(text, chunkSize: 300, overlap: 100);

        chunks.Should().HaveCountGreaterThan(1);

        // Consecutive chunks must share text, otherwise a fact straddling the cut exists only as
        // two halves and is retrievable as neither.
        var firstTail = chunks[0][^50..];
        chunks[1].Should().Contain(firstTail.Split(' ')[^2]);
    }

    [Fact]
    public void TerminatesOnTextWithNoBoundariesAtAll()
    {
        // Pathological input must still make forward progress rather than loop or degenerate into
        // single-character chunks.
        var text = new string('x', 5_000);

        var chunks = TextChunker.Split(text, chunkSize: 256, overlap: 64);

        chunks.Should().NotBeEmpty();
        chunks.Should().OnlyContain(chunk => chunk.Length <= 256);
        string.Concat(chunks).Length.Should().BeGreaterThanOrEqualTo(text.Length);
    }

    [Fact]
    public void CollapsesExtractionWhitespace_ButKeepsParagraphBreaks()
    {
        var text = "Heading\n\n\n\nBody     text     with      spacing.";

        var chunks = TextChunker.Split(text, chunkSize: 1000, overlap: 0);

        chunks.Should().ContainSingle();
        chunks[0].Should().Contain("Heading\n\nBody");
        chunks[0].Should().NotContain("     ");
    }

    [Theory]
    [InlineData(32, 0)]
    [InlineData(256, 256)]
    [InlineData(256, 300)]
    public void RejectsInvalidChunkingParameters(int chunkSize, int overlap)
    {
        // Overlap greater than or equal to the chunk size would never advance.
        var act = () => TextChunker.Split("some text", chunkSize, overlap);

        act.Should().Throw<ArgumentOutOfRangeException>();
    }
}
