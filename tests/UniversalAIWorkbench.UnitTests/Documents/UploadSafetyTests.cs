using FluentAssertions;
using UniversalAIWorkbench.Application.Documents;
using UniversalAIWorkbench.Domain.Common;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Documents;

/// <summary>
/// A filename arrives from outside the system and is about to become part of a path. These are
/// the cases that matter.
/// </summary>
public class SafeFileNameTests
{
    private static readonly Guid DocumentId = Guid.Parse("01a099b8-ceee-7434-93b5-663f32b6085d");

    [Theory]
    [InlineData("../../../../etc/passwd")]
    [InlineData("..\\..\\windows\\system32\\config\\sam")]
    [InlineData("/etc/shadow")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("....//....//secret")]
    public void StripsEveryTraversalAttempt(string hostile)
    {
        var safe = SafeFileName.Create(DocumentId, version: 1, hostile);

        safe.Should().NotContain("..");
        safe.Should().NotContain("/");
        safe.Should().NotContain("\\");
        safe.Should().NotContain(":");
    }

    [Theory]
    [InlineData("report<script>.txt")]
    [InlineData("file\u0000name.txt")]
    [InlineData("na\nme.txt")]
    [InlineData("spaces and (parens).txt")]
    public void KeepsOnlyAnAllowListOfCharacters(string awkward)
    {
        // An allow-list rather than a blocklist, because the set of characters a filesystem treats
        // specially is longer than anyone remembers - trailing dots and spaces that Windows
        // silently strips, reserved device names, control characters.
        var safe = SafeFileName.Create(DocumentId, version: 1, awkward);

        safe.Should().MatchRegex("^[A-Za-z0-9._-]+$");
    }

    [Fact]
    public void RecordsTheActualVersion()
    {
        // This was a real defect: every upload was filed as v1 because the name was built before
        // ingestion reported which version it had become. A second upload was indexed as version
        // 2 and stored as v1.
        SafeFileName.Create(DocumentId, version: 2, "policy.pdf").Should().Contain("-v2-");
        SafeFileName.Create(DocumentId, version: 17, "policy.pdf").Should().Contain("-v17-");
    }

    [Fact]
    public void IncludesTheDocumentIdSoTwoUploadsOfOneNameDoNotCollide()
    {
        var first = SafeFileName.Create(Guid.CreateVersion7(), 1, "report.pdf");
        var second = SafeFileName.Create(Guid.CreateVersion7(), 1, "report.pdf");

        first.Should().NotBe(second);
    }

    [Fact]
    public void SurvivesANameWithNothingUsableInIt()
    {
        var safe = SafeFileName.Create(DocumentId, version: 1, "???.txt");

        safe.Should().Contain("document");
        safe.Should().EndWith(".txt");
    }

    [Fact]
    public void PreservesTheExtensionSoTheFormatStaysIdentifiable()
    {
        SafeFileName.Create(DocumentId, 1, "quarterly-report.PDF").Should().EndWith(".pdf");
    }
}

/// <summary>
/// The declared content type and the extension are both supplied by the caller, so neither is
/// evidence of anything. These check that the bytes are consulted instead.
/// </summary>
public class FileSignatureTests
{
    private static readonly byte[] PdfHeader = "%PDF-1.7"u8.ToArray();
    private static readonly byte[] ZipHeader = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00];

    [Fact]
    public void AcceptsAPdfThatReallyIsOne()
    {
        FileSignature.Verify("pdf", PdfHeader).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void RejectsAZipRenamedToPdf()
    {
        var result = FileSignature.Verify("pdf", ZipHeader);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.signature_mismatch");
    }

    [Fact]
    public void AcceptsADocxBecauseItIsAZip()
    {
        FileSignature.Verify("docx", ZipHeader).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void RejectsAPlainFileRenamedToDocx()
    {
        // The one that matters most: the DOCX parser opens a zip, and a decompression bomb is the
        // shape of attack that path is exposed to.
        FileSignature.Verify("docx", "Hello there"u8).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void AllowsTextFormats_WhichHaveNoSignatureToCheck()
    {
        // Text has no magic bytes. It is bounded by the parser instead, not by a signature that
        // does not exist.
        foreach (var extension in new[] { "txt", "md", "csv", "json" })
        {
            FileSignature.Verify(extension, "anything at all"u8).IsSuccess.Should().BeTrue();
        }
    }

    [Fact]
    public void RejectsATruncatedHeaderRatherThanReadingPastIt()
    {
        // A file shorter than the signature must not index out of bounds.
        FileSignature.Verify("pdf", "%P"u8).IsSuccess.Should().BeFalse();
    }
}

public class DocumentParserRegistryTests
{
    private static DocumentParserRegistry Registry() =>
        new([new StubParser("txt", "md"), new StubParser("pdf")]);

    [Fact]
    public void ResolvesByExtension_CaseInsensitively()
    {
        Registry().Resolve("Report.PDF").IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void RefusesAnUnsupportedFormat_AndSaysWhatIsSupported()
    {
        var result = Registry().Resolve("payload.sh");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("document.unsupported_format");

        // The message lists the formats, because an error a caller cannot act on is a support
        // ticket rather than a rejection.
        result.Error.Message.Should().Contain(".pdf");
    }

    [Fact]
    public void RefusesAFileWithNoExtension()
    {
        Registry().Resolve("README").IsSuccess.Should().BeFalse();
    }

    [Fact]
    public void RefusesTwoParsersClaimingOneFormat()
    {
        // Otherwise which parser runs would depend on registration order, which is the kind of
        // thing that changes silently and is then very hard to explain.
        var act = () => new DocumentParserRegistry([new StubParser("pdf"), new StubParser("pdf")]);

        act.Should().Throw<InvalidOperationException>();
    }

    private sealed class StubParser : IDocumentParser
    {
        public StubParser(params string[] extensions) =>
            Extensions = extensions.ToHashSet(StringComparer.OrdinalIgnoreCase);

        public IReadOnlySet<string> Extensions { get; }

        public Task<Result<ParsedDocument>> ParseAsync(
            Stream content, CancellationToken cancellationToken) =>
            Task.FromResult(Result<ParsedDocument>.Success(new ParsedDocument("text", "stub", false)));
    }
}
