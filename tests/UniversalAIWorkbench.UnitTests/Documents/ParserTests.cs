using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Documents;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Infrastructure.Documents;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Documents;

/// <summary>
/// What a parser produces is what the embedding model sees, so these assert on the shape of the
/// text rather than only on success. A parse that "succeeds" into unretrievable text is the
/// failure that would otherwise go unnoticed until an answer came back wrong.
/// </summary>
public class CsvParserTests
{
    private static async Task<ParsedDocument> ParseAsync(string csv)
    {
        var result = await new CsvParser().ParseAsync(Stream(csv), CancellationToken.None);
        result.IsSuccess.Should().BeTrue(result.Error?.Message);
        return result.Value;
    }

    private static MemoryStream Stream(string content) => new(Encoding.UTF8.GetBytes(content));

    [Fact]
    public async Task RendersEachCellWithItsColumnName()
    {
        // The whole point of the format. "ORD-1001,Delivered" carries no meaning once separated
        // from its header; "status: Delivered" is retrievable on its own.
        var parsed = await ParseAsync("order,status\nORD-1001,Delivered\n");

        parsed.Text.Should().Contain("order: ORD-1001");
        parsed.Text.Should().Contain("status: Delivered");
    }

    [Fact]
    public async Task KeepsACommaThatIsInsideQuotes()
    {
        var parsed = await ParseAsync("name,note\nAcme,\"Paid, in full\"\n");

        parsed.Text.Should().Contain("note: Paid, in full");
    }

    [Fact]
    public async Task TreatsADoubledQuoteAsALiteralQuote()
    {
        var parsed = await ParseAsync("name,note\nAcme,\"He said \"\"yes\"\"\"\n");

        parsed.Text.Should().Contain("note: He said \"yes\"");
    }

    [Fact]
    public async Task NamesColumnsThatTheHeaderDidNotDeclare()
    {
        // A ragged row is common in exported data. Dropping the extra value would lose content
        // silently; a positional name keeps it without pretending to know what it is.
        var parsed = await ParseAsync("name\nAcme,extra\n");

        parsed.Text.Should().Contain("column2: extra");
    }

    [Fact]
    public async Task SkipsEmptyCellsRatherThanEmittingBlankLabels()
    {
        var parsed = await ParseAsync("name,note\nAcme,\n");

        parsed.Text.Should().NotContain("note:");
    }

    [Fact]
    public async Task SeparatesRowsSoTheChunkerCanSplitOnARecordBoundary()
    {
        var parsed = await ParseAsync("name\nAcme\nContoso\n");

        parsed.Text.Should().Contain("name: Acme\n\nname: Contoso");
    }

    [Fact]
    public async Task CapsOneOversizedFieldAndReportsTheTruncation()
    {
        var huge = new string('x', DocumentLimits.MaxCsvFieldCharacters + 500);
        var parsed = await ParseAsync($"name,blob\nAcme,{huge}\n");

        parsed.Truncated.Should().BeTrue();
        parsed.Text.Should().Contain("...");
        parsed.Text.Length.Should().BeLessThan(huge.Length);
    }

    [Fact]
    public async Task RefusesAHeaderWithNoRows()
    {
        var result = await new CsvParser().ParseAsync(Stream("name,status\n"), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.empty");
    }

    [Fact]
    public async Task RefusesAnEmptyFile()
    {
        var result = await new CsvParser().ParseAsync(Stream(string.Empty), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task ReportsAFullyReadFileAsNotTruncated()
    {
        // Guards the inference used in place of reader.EndOfStream, which would block on an async
        // reader. If that inference inverts, every clean upload starts warning about truncation.
        var parsed = await ParseAsync("name\nAcme\nContoso\n");

        parsed.Truncated.Should().BeFalse();
    }
}

public class JsonParserTests
{
    private static Task<Result<ParsedDocument>> ParseAsync(string json) =>
        new JsonParser().ParseAsync(
            new MemoryStream(Encoding.UTF8.GetBytes(json)), CancellationToken.None);

    [Fact]
    public async Task FlattensNestingIntoARetrievablePath()
    {
        var result = await ParseAsync("""{"customer":{"address":{"city":"Berlin"}}}""");

        result.Value.Text.Should().Contain("customer.address.city: Berlin");
    }

    [Fact]
    public async Task IndexesArrayElementsByPosition()
    {
        var result = await ParseAsync("""{"tags":["urgent","billing"]}""");

        result.Value.Text.Should().Contain("tags[0]: urgent");
        result.Value.Text.Should().Contain("tags[1]: billing");
    }

    [Fact]
    public async Task KeepsNumbersAndBooleansExactlyAsTheDocumentWroteThem()
    {
        // JsonElement.ToString reformats: a boolean came back as .NET's "True", and 1.50 came
        // back as 1.5. Both are values a model would quote back in a form the source never used.
        var result = await ParseAsync("""{"count":42,"price":1.50,"active":true}""");

        result.Value.Text.Should().Contain("count: 42");
        result.Value.Text.Should().Contain("price: 1.50");
        result.Value.Text.Should().Contain("active: true");
    }

    [Fact]
    public async Task UnescapesStringsRatherThanIndexingTheEscapeSequences()
    {
        var result = await ParseAsync("""{"note":"Line\ntwo & more"}""");

        result.Value.Text.Should().Contain("Line\ntwo & more");
    }

    [Fact]
    public async Task OmitsNullsRatherThanIndexingTheWordNull()
    {
        // "note: null" would be retrievable, and would read as a statement about the note.
        var result = await ParseAsync("""{"note":null,"name":"Acme"}""");

        result.Value.Text.Should().NotContain("note");
        result.Value.Text.Should().Contain("name: Acme");
    }

    [Fact]
    public async Task RefusesJsonNestedBeyondTheDepthLimit()
    {
        // The denial-of-service shape for a recursive walk.
        var deep = string.Concat(Enumerable.Repeat("""{"a":""", 40))
            + "1"
            + new string('}', 40);

        var result = await ParseAsync(deep);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.invalid_json");
    }

    [Fact]
    public async Task RefusesMalformedJson()
    {
        var result = await ParseAsync("""{"name": }""");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.invalid_json");
    }

    [Fact]
    public async Task RefusesAStructureThatHoldsNoValues()
    {
        var result = await ParseAsync("{}");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.empty");
    }
}

public class PlainTextParserTests
{
    private static Task<Result<ParsedDocument>> ParseAsync(string text) =>
        new PlainTextParser().ParseAsync(
            new MemoryStream(Encoding.UTF8.GetBytes(text)), CancellationToken.None);

    [Fact]
    public async Task ReadsTextUnchanged()
    {
        var result = await ParseAsync("Refunds are issued within 3 business days.");

        result.Value.Text.Should().Be("Refunds are issued within 3 business days.");
        result.Value.Truncated.Should().BeFalse();
    }

    [Fact]
    public async Task RefusesAFileOfOnlyWhitespace()
    {
        // Not a parse failure but an ingest that would produce no chunks, caught here where the
        // caller can still be told why.
        var result = await ParseAsync("   \n\n\t  ");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.empty");
    }

    [Fact]
    public async Task StripsAByteOrderMarkRatherThanIndexingIt()
    {
        using var stream = new MemoryStream([.. Encoding.UTF8.GetPreamble(), .. "Hello"u8]);

        var result = await new PlainTextParser().ParseAsync(stream, CancellationToken.None);

        result.Value.Text.Should().Be("Hello");
    }
}

public class PdfParserTests
{
    [Fact]
    public async Task RefusesSomethingThatIsNotAPdf_WithoutLeakingParserDetail()
    {
        var parser = new PdfParser(NullLogger<PdfParser>.Instance);

        var result = await parser.ParseAsync(
            new MemoryStream("%PDF-1.7 but truncated here"u8.ToArray()), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.parse_failed");

        // A library exception carries structural detail about the file and the parser version.
        // It is logged, never returned.
        result.Error.Message.Should().NotContainAny("PdfPig", "Exception", "   at ");
    }
}
