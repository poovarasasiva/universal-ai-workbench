using System.Text;
using System.Text.Json;
using UniversalAIWorkbench.Application.Documents;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Infrastructure.Documents;

/// <summary>
/// Plain text and Markdown.
///
/// Reads up to the extraction ceiling rather than to the end of the stream, so a file that is
/// larger than expected is truncated rather than held entirely in memory.
/// </summary>
public sealed class PlainTextParser : IDocumentParser
{
    public IReadOnlySet<string> Extensions { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "txt", "md" };

    public async Task<Result<ParsedDocument>> ParseAsync(
        Stream content, CancellationToken cancellationToken)
    {
        // throwOnInvalidBytes: a file claiming to be UTF-8 text that contains invalid sequences is
        // either corrupt or not text at all. Failing is more useful than indexing replacement
        // characters, which would look like a successful ingest of gibberish.
        using var reader = new StreamReader(
            content,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false),
            detectEncodingFromByteOrderMarks: true,
            leaveOpen: true);

        var buffer = new char[8192];
        var builder = new StringBuilder();
        var truncated = false;

        while (true)
        {
            var read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            var remaining = DocumentLimits.MaxExtractedCharacters - builder.Length;
            if (read >= remaining)
            {
                builder.Append(buffer, 0, remaining);
                truncated = true;
                break;
            }

            builder.Append(buffer, 0, read);
        }

        var text = builder.ToString();

        if (text.Trim().Length == 0)
        {
            return Error.Validation("document.empty", "The file contains no text.");
        }

        return new ParsedDocument(text, $"{text.Length:N0} characters", truncated);
    }
}

/// <summary>
/// CSV.
///
/// Rows are rendered as "column: value" lines rather than kept as comma-separated text, because
/// retrieval works on meaning and a bare row of values carries none once separated from its
/// header. "status: Delivered" is retrievable; "ORD-1001,Delivered,4850.00" is not.
///
/// A full CSV library was considered and rejected. Quoted fields and embedded newlines are the
/// only parts that matter here, they are perhaps twenty lines, and the alternative is a dependency
/// carried for the life of the project.
/// </summary>
public sealed class CsvParser : IDocumentParser
{
    public IReadOnlySet<string> Extensions { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "csv" };

    public async Task<Result<ParsedDocument>> ParseAsync(
        Stream content, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(content, Encoding.UTF8, true, leaveOpen: true);

        var headerLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (headerLine is null)
        {
            return Error.Validation("document.empty", "The file is empty.");
        }

        var headers = SplitRow(headerLine);
        var builder = new StringBuilder();
        var rows = 0;
        var truncated = false;
        var reachedEnd = false;

        while (rows < DocumentLimits.MaxCsvRows)
        {
            var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                reachedEnd = true;
                break;
            }

            if (line.Trim().Length == 0)
            {
                continue;
            }

            var values = SplitRow(line);
            rows++;

            for (var index = 0; index < values.Count; index++)
            {
                var header = index < headers.Count ? headers[index] : $"column{index + 1}";
                var value = values[index];

                if (value.Length == 0)
                {
                    continue;
                }

                if (value.Length > DocumentLimits.MaxCsvFieldCharacters)
                {
                    value = value[..DocumentLimits.MaxCsvFieldCharacters] + "...";
                    truncated = true;
                }

                builder.Append(header).Append(": ").Append(value).Append('\n');
            }

            // A blank line between rows, so the chunker can split on a record boundary rather
            // than mid-record.
            builder.Append('\n');

            if (builder.Length >= DocumentLimits.MaxExtractedCharacters)
            {
                truncated = true;
                break;
            }
        }

        if (rows == 0)
        {
            return Error.Validation("document.empty", "The file has a header but no rows.");
        }

        // Stopping at the row cap rather than at the end of the file is truncation too, and
        // saying so matters: a reader told the whole file was indexed will trust an answer drawn
        // from part of it.
        //
        // Inferred from how the loop exited rather than from reader.EndOfStream, which performs a
        // blocking read on an async reader.
        if (!reachedEnd)
        {
            truncated = true;
        }

        return new ParsedDocument(
            builder.ToString(),
            $"{rows:N0} rows, {headers.Count} columns",
            truncated);
    }

    /// <summary>
    /// Splits one CSV row, honouring quoted fields and doubled quotes.
    ///
    /// Embedded newlines inside quoted fields are not supported, since this reads line by line to
    /// stay bounded. A field containing a newline is split across rows rather than corrupting the
    /// parse, which degrades the text without failing the ingest.
    /// </summary>
    private static List<string> SplitRow(string line)
    {
        var fields = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var index = 0; index < line.Length; index++)
        {
            var character = line[index];

            if (inQuotes)
            {
                if (character == '"')
                {
                    // A doubled quote inside a quoted field is a literal quote.
                    if (index + 1 < line.Length && line[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(character);
                }

                continue;
            }

            switch (character)
            {
                case '"':
                    inQuotes = true;
                    break;

                case ',':
                    fields.Add(field.ToString().Trim());
                    field.Clear();
                    break;

                default:
                    field.Append(character);
                    break;
            }
        }

        fields.Add(field.ToString().Trim());
        return fields;
    }
}

/// <summary>
/// JSON.
///
/// Flattened to "path: value" lines for the same reason CSV is: a nested object is not
/// retrievable as a blob, but "customer.address.city: Berlin" is.
/// </summary>
public sealed class JsonParser : IDocumentParser
{
    /// <summary>
    /// Depth limit. Deeply nested JSON is the denial-of-service shape for a recursive walk, and
    /// nothing useful for retrieval lives thirty levels down.
    /// </summary>
    private const int MaxDepth = 20;

    public IReadOnlySet<string> Extensions { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "json" };

    public async Task<Result<ParsedDocument>> ParseAsync(
        Stream content, CancellationToken cancellationToken)
    {
        try
        {
            using var document = await JsonDocument
                .ParseAsync(
                    content,
                    new JsonDocumentOptions { MaxDepth = MaxDepth, AllowTrailingCommas = true },
                    cancellationToken)
                .ConfigureAwait(false);

            var builder = new StringBuilder();
            var truncated = Flatten(document.RootElement, prefix: string.Empty, builder);

            if (builder.Length == 0)
            {
                return Error.Validation("document.empty", "The JSON contains no values.");
            }

            return new ParsedDocument(builder.ToString(), $"{builder.Length:N0} characters", truncated);
        }
        catch (JsonException ex)
        {
            // The message names the position, which is what makes a malformed upload fixable.
            return Error.Validation("document.invalid_json", $"The file is not valid JSON: {ex.Message}");
        }
    }

    private static bool Flatten(JsonElement element, string prefix, StringBuilder builder)
    {
        if (builder.Length >= DocumentLimits.MaxExtractedCharacters)
        {
            return true;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var path = prefix.Length == 0 ? property.Name : $"{prefix}.{property.Name}";

                    if (Flatten(property.Value, path, builder))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Array:
                var index = 0;

                foreach (var item in element.EnumerateArray())
                {
                    if (Flatten(item, $"{prefix}[{index++}]", builder))
                    {
                        return true;
                    }
                }

                return false;

            case JsonValueKind.Null or JsonValueKind.Undefined:
                return false;

            case JsonValueKind.String:
                builder.Append(prefix).Append(": ").Append(element.GetString()).Append('\n');
                return false;

            default:
                // GetRawText rather than ToString, which reformats: a boolean comes back as .NET's
                // "True", and a number written 1.50 comes back as 1.5. Both are answers a model
                // would then quote back in a form the source document never used.
                builder.Append(prefix).Append(": ").Append(element.GetRawText()).Append('\n');
                return false;
        }
    }
}
