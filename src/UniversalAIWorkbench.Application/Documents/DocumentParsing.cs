using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Documents;

/// <param name="Text">Normalised, plain text. Everything downstream works on this.</param>
/// <param name="Detail">
/// What the parser saw - page count, sheet names, row counts. Useful in the UI and in a failure
/// report, and deliberately not fed to a model.
/// </param>
public sealed record ParsedDocument(string Text, string Detail, bool Truncated);

/// <summary>
/// Extracts text from one family of file formats.
///
/// Parsers receive a stream and must treat it as hostile. A document arrives from outside the
/// system, so the interesting failures are not malformed files - those simply throw - but files
/// that are structurally valid and adversarially large: a PDF with fifty thousand pages, a DOCX
/// whose zip expands to gigabytes, a CSV with a single line of a hundred megabytes.
///
/// Every implementation therefore stops at a bound rather than reading to the end.
/// </summary>
public interface IDocumentParser
{
    /// <summary>Formats this parser handles, as lowercase extensions without the dot.</summary>
    IReadOnlySet<string> Extensions { get; }

    Task<Result<ParsedDocument>> ParseAsync(Stream content, CancellationToken cancellationToken);
}

/// <summary>
/// Limits applied to every upload, before and during parsing.
///
/// Two separate ceilings, because they defend different things. The upload limit bounds what
/// reaches the disk. The extracted-text limit bounds what reaches the embedding model and the
/// vector store, and it has to be separate because compressed formats expand: a few hundred
/// kilobytes of DOCX is a zip, and a zip can be made to unpack into gigabytes.
/// </summary>
public static class DocumentLimits
{
    public const long MaxUploadBytes = 25 * 1024 * 1024;

    /// <summary>
    /// Roughly a large book. Beyond this the text is truncated and the caller is told, rather
    /// than the ingest quietly consuming an unbounded amount of embedding compute.
    /// </summary>
    public const int MaxExtractedCharacters = 2_000_000;

    public const int MaxPdfPages = 2_000;

    public const int MaxCsvRows = 50_000;

    /// <summary>
    /// A single field longer than this is almost certainly not prose. Capping it stops one
    /// pathological cell from dominating a chunk.
    /// </summary>
    public const int MaxCsvFieldCharacters = 4_000;
}

/// <summary>
/// Chooses a parser and enforces what must hold regardless of which one runs.
/// </summary>
public sealed class DocumentParserRegistry
{
    private readonly IReadOnlyDictionary<string, IDocumentParser> _parsers;

    public DocumentParserRegistry(IEnumerable<IDocumentParser> parsers)
    {
        var map = new Dictionary<string, IDocumentParser>(StringComparer.OrdinalIgnoreCase);

        foreach (var parser in parsers)
        {
            foreach (var extension in parser.Extensions)
            {
                if (!map.TryAdd(extension, parser))
                {
                    throw new InvalidOperationException(
                        $"Two parsers both claim '{extension}'. A format must have one owner, or "
                        + "which one runs would depend on registration order.");
                }
            }
        }

        _parsers = map;
    }

    public IReadOnlyCollection<string> SupportedExtensions => _parsers.Keys.ToList();

    public bool Supports(string extension) => _parsers.ContainsKey(Normalise(extension));

    public Result<IDocumentParser> Resolve(string fileName)
    {
        var extension = Normalise(Path.GetExtension(fileName));

        if (extension.Length == 0)
        {
            return Error.Validation(
                "document.no_extension",
                "The file has no extension, so its format cannot be determined.");
        }

        return _parsers.TryGetValue(extension, out var parser)
            ? Result<IDocumentParser>.Success(parser)
            : Error.Validation(
                "document.unsupported_format",
                $"'.{extension}' is not supported. Supported formats: "
                + string.Join(", ", SupportedExtensions.Order().Select(item => $".{item}")) + ".");
    }

    private static string Normalise(string extension) => extension.TrimStart('.').ToLowerInvariant();
}

/// <summary>
/// Checks that a file's bytes match the format its name claims.
///
/// The declared content type and the extension are both attacker-controlled, so neither is
/// evidence of anything. This reads the leading bytes instead.
///
/// The point is not that a disguised file would necessarily do harm - the parsers are bounded
/// either way - but that a .txt which is really a zip would be handed to the text parser and
/// produce garbage, and a zip handed to the DOCX parser is where the expansion risk lives.
/// Matching the two removes the ambiguity before it reaches a parser.
/// </summary>
public static class FileSignature
{
    private static readonly byte[] Pdf = "%PDF"u8.ToArray();

    /// <summary>Local file header of a zip archive. DOCX and XLSX are both zips.</summary>
    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04];

    public static Result Verify(string extension, ReadOnlySpan<byte> leadingBytes)
    {
        var normalised = extension.TrimStart('.').ToLowerInvariant();

        return normalised switch
        {
            "pdf" => Expect(leadingBytes, Pdf, "PDF"),
            "docx" => Expect(leadingBytes, Zip, "DOCX"),

            // Text formats have no signature to check. They are handled by bounded reading and
            // by encoding validation in the parser instead.
            "txt" or "md" or "csv" or "json" => Result.Success(),

            _ => Result.Success()
        };
    }

    private static Result Expect(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected, string format)
    {
        if (actual.Length >= expected.Length && actual[..expected.Length].SequenceEqual(expected))
        {
            return Result.Success();
        }

        return Error.Validation(
            "document.signature_mismatch",
            $"The file does not appear to be a {format}. Its contents do not match its extension.");
    }
}

/// <summary>
/// Produces a safe storage name from a user-supplied filename.
///
/// A filename arrives from outside and is about to become part of a path. Directory traversal is
/// the obvious risk; the less obvious ones are Windows reserved device names, trailing dots and
/// spaces that Windows silently strips, and control characters. Rather than blocklisting those
/// individually, this keeps only an allow-list of characters and prefixes the result with an
/// identifier, so two uploads of "report.pdf" never collide either.
/// </summary>
public static class SafeFileName
{
    private const int MaxLength = 120;

    public static string Create(Guid documentId, int version, string originalName)
    {
        var extension = Path.GetExtension(originalName).TrimStart('.').ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(originalName);

        var safe = new string(stem
            .Where(character => char.IsLetterOrDigit(character) || character is '-' or '_')
            .Take(MaxLength)
            .ToArray());

        if (safe.Length == 0)
        {
            safe = "document";
        }

        var safeExtension = new string(extension
            .Where(char.IsLetterOrDigit)
            .Take(10)
            .ToArray());

        return safeExtension.Length == 0
            ? $"{documentId:N}-v{version}-{safe}"
            : $"{documentId:N}-v{version}-{safe}.{safeExtension}";
    }
}
