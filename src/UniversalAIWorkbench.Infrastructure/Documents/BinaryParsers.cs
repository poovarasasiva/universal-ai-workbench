using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UniversalAIWorkbench.Application.Documents;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Infrastructure.Documents;

/// <summary>
/// PDF text extraction.
///
/// Page count is capped rather than trusted. A valid PDF can declare tens of thousands of pages,
/// and extraction cost scales with them - so the bound has to be on pages processed, not only on
/// characters produced.
///
/// Scanned PDFs are the known gap: a page of images yields no text, and this reports that rather
/// than silently indexing an empty document. Optical recognition is what Azure Document
/// Intelligence is for in the cloud profile, and there is no free local equivalent worth the
/// dependency here.
/// </summary>
public sealed class PdfParser : IDocumentParser
{
    private readonly ILogger<PdfParser> _logger;

    public PdfParser(ILogger<PdfParser> logger) => _logger = logger;

    public IReadOnlySet<string> Extensions { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "pdf" };

    public async Task<Result<ParsedDocument>> ParseAsync(
        Stream content, CancellationToken cancellationToken)
    {
        // PdfPig needs random access, and the upload stream may not be seekable.
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;

        try
        {
            using var pdf = PdfDocument.Open(buffer);

            var builder = new StringBuilder();
            var truncated = false;
            var pagesRead = 0;
            var pagesWithoutText = 0;

            var pageCount = Math.Min(pdf.NumberOfPages, DocumentLimits.MaxPdfPages);

            if (pdf.NumberOfPages > DocumentLimits.MaxPdfPages)
            {
                _logger.LogWarning(
                    "PDF has {Total} pages; extracting the first {Limit}.",
                    pdf.NumberOfPages, DocumentLimits.MaxPdfPages);

                truncated = true;
            }

            for (var number = 1; number <= pageCount; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var page = pdf.GetPage(number);

                // ContentOrderTextExtractor reads in the order the content stream declares, which
                // follows the reading order far more often than raw glyph positions do. Glyph
                // order interleaves columns, producing text that embeds badly and quotes worse.
                var text = ContentOrderTextExtractor.GetText(page);

                if (string.IsNullOrWhiteSpace(text))
                {
                    pagesWithoutText++;
                    continue;
                }

                pagesRead++;

                // A page marker gives the chunker a natural boundary and gives a citation
                // somewhere to point.
                builder.Append("\n[page ").Append(number).Append("]\n").Append(text).Append('\n');

                if (builder.Length >= DocumentLimits.MaxExtractedCharacters)
                {
                    truncated = true;
                    break;
                }
            }

            if (builder.Length == 0)
            {
                return Error.Validation(
                    "document.no_text",
                    pagesWithoutText > 0
                        ? $"No text could be extracted from {pagesWithoutText} page(s). "
                          + "The PDF is probably scanned images, which needs optical recognition."
                        : "The PDF contains no extractable text.");
            }

            var detail = $"{pagesRead} of {pdf.NumberOfPages} page(s)";
            if (pagesWithoutText > 0)
            {
                detail += $", {pagesWithoutText} with no text";
            }

            return new ParsedDocument(builder.ToString(), detail, truncated);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Parser detail is logged, never returned: a library exception can carry structural
            // information about the file and about the parser version in use.
            _logger.LogWarning(ex, "PDF parsing failed.");

            return Error.Validation(
                "document.parse_failed", "The PDF could not be read. It may be corrupt or encrypted.");
        }
    }
}

/// <summary>
/// DOCX text extraction.
///
/// A DOCX is a zip, which makes it the one format here with a genuine decompression-bomb risk: a
/// few hundred kilobytes can be crafted to expand into gigabytes. The extraction ceiling is
/// therefore checked as paragraphs accumulate rather than after the document is read, so a bomb
/// stops early instead of exhausting memory first and being measured afterwards.
/// </summary>
public sealed class DocxParser : IDocumentParser
{
    private readonly ILogger<DocxParser> _logger;

    public DocxParser(ILogger<DocxParser> logger) => _logger = logger;

    public IReadOnlySet<string> Extensions { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "docx" };

    public async Task<Result<ParsedDocument>> ParseAsync(
        Stream content, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;

        try
        {
            using var document = WordprocessingDocument.Open(buffer, isEditable: false);

            // Both the main part and its body are nullable: a structurally valid package can
            // carry neither, which a cast would turn into a crash rather than a clear refusal.
            var body = document.MainDocumentPart?.Document?.Body;
            if (body is null)
            {
                return Error.Validation("document.empty", "The document has no body.");
            }

            var builder = new StringBuilder();
            var truncated = false;
            var paragraphs = 0;
            var tables = 0;

            foreach (var element in body.ChildElements)
            {
                cancellationToken.ThrowIfCancellationRequested();

                switch (element)
                {
                    case Paragraph paragraph:
                    {
                        var text = paragraph.InnerText;

                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            builder.Append(text).Append("\n\n");
                            paragraphs++;
                        }

                        break;
                    }

                    case Table table:
                    {
                        tables++;

                        // Rendered as "cell | cell" lines. A table flattened into a run of words
                        // loses the row structure that makes it meaningful.
                        foreach (var row in table.Elements<TableRow>())
                        {
                            var cells = row.Elements<TableCell>()
                                .Select(cell => cell.InnerText.Trim())
                                .Where(value => value.Length > 0);

                            var line = string.Join(" | ", cells);

                            if (line.Length > 0)
                            {
                                builder.Append(line).Append('\n');
                            }
                        }

                        builder.Append('\n');
                        break;
                    }
                }

                // Checked inside the loop, so an archive engineered to expand stops here rather
                // than after everything has been materialised.
                if (builder.Length >= DocumentLimits.MaxExtractedCharacters)
                {
                    truncated = true;
                    break;
                }
            }

            if (builder.Length == 0)
            {
                return Error.Validation("document.no_text", "The document contains no text.");
            }

            var detail = $"{paragraphs} paragraph(s)";
            if (tables > 0)
            {
                detail += $", {tables} table(s)";
            }

            return new ParsedDocument(builder.ToString(), detail, truncated);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "DOCX parsing failed.");

            return Error.Validation(
                "document.parse_failed",
                "The document could not be read. It may be corrupt, password-protected, or an "
                + "older .doc rather than .docx.");
        }
    }
}
