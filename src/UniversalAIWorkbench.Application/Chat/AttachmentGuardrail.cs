using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.Application.Chat;

/// <summary>Decoded, checked image bytes ready to hand to a provider.</summary>
public sealed record ValidatedImage(byte[] Bytes, string MediaType, string? Name);

/// <summary>
/// Checks images before any of them reach a model.
///
/// The same principle as the text guardrail: a request that will be refused should be refused
/// before it costs anything, and the reason should say which rule it broke rather than surfacing
/// as a provider error nobody can act on.
///
/// Every check here is on the decoded bytes or an allow-list, never on what the caller said the
/// data is. A declared media type is a claim.
/// </summary>
public sealed class AttachmentGuardrail
{
    private readonly IOptionsMonitor<MultimodalOptions> _options;

    public AttachmentGuardrail(IOptionsMonitor<MultimodalOptions> options) => _options = options;

    public bool Enabled => _options.CurrentValue.Enabled;

    public Result<IReadOnlyList<ValidatedImage>> Validate(IReadOnlyList<ImageAttachment> attachments)
    {
        var options = _options.CurrentValue;

        if (attachments.Count == 0)
        {
            return Result<IReadOnlyList<ValidatedImage>>.Success([]);
        }

        if (!options.Enabled)
        {
            // Refused here rather than at the model call. Accepting an image and failing later
            // would spend a round trip to tell the caller something knowable up front.
            return Error.Validation(
                "attachment.disabled",
                "This deployment does not accept images. No vision-capable model is configured.");
        }

        if (attachments.Count > options.MaxImages)
        {
            return Error.Validation(
                "attachment.too_many",
                $"At most {options.MaxImages} images per request; {attachments.Count} were sent.");
        }

        var validated = new List<ValidatedImage>(attachments.Count);

        foreach (var attachment in attachments)
        {
            if (!options.AllowedMediaTypes.Contains(attachment.MediaType, StringComparer.OrdinalIgnoreCase))
            {
                return Error.Validation(
                    "attachment.type_not_allowed",
                    $"'{attachment.MediaType}' is not an accepted image type. "
                    + $"Accepted: {string.Join(", ", options.AllowedMediaTypes)}.");
            }

            byte[] bytes;

            try
            {
                bytes = Convert.FromBase64String(attachment.Data);
            }
            catch (FormatException)
            {
                return Error.Validation(
                    "attachment.not_base64", "An image was not valid base64.");
            }

            if (bytes.Length == 0)
            {
                return Error.Validation("attachment.empty", "An image contained no data.");
            }

            // Measured on the decoded bytes. Checking the base64 length would let a caller through
            // with roughly a third more data than the limit claims to allow.
            if (bytes.Length > options.MaxBytes)
            {
                return Error.Validation(
                    "attachment.too_large",
                    $"An image is {bytes.Length / 1024}KB and the limit is {options.MaxBytes / 1024}KB.");
            }

            if (!LooksLike(bytes, attachment.MediaType))
            {
                // The declared type and the actual bytes disagree. Not necessarily an attack - a
                // renamed file does this - but a provider given a mislabelled image fails in a way
                // that reads as a platform fault, and trusting the label is how a non-image reaches
                // a decoder.
                return Error.Validation(
                    "attachment.type_mismatch",
                    $"An image is declared as '{attachment.MediaType}' but its contents are not that format.");
            }

            validated.Add(new ValidatedImage(bytes, attachment.MediaType, attachment.Name));
        }

        return Result<IReadOnlyList<ValidatedImage>>.Success(validated);
    }

    /// <summary>
    /// Checks the leading bytes against the declared type.
    ///
    /// Not a full parse - that is the decoder's job and doing it here would mean carrying an image
    /// library to answer a question the magic number already answers. It catches the case that
    /// matters: something that is not the format it claims to be.
    /// </summary>
    private static bool LooksLike(byte[] bytes, string mediaType) => mediaType.ToLowerInvariant() switch
    {
        "image/png" => Starts(bytes, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
        "image/jpeg" => Starts(bytes, [0xFF, 0xD8, 0xFF]),
        "image/gif" => Starts(bytes, "GIF87a"u8) || Starts(bytes, "GIF89a"u8),

        // RIFF....WEBP - the size sits between the two markers, so both ends are checked.
        "image/webp" => bytes.Length > 12
            && Starts(bytes, "RIFF"u8)
            && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8),

        _ => false
    };

    private static bool Starts(byte[] bytes, ReadOnlySpan<byte> signature) =>
        bytes.Length >= signature.Length && bytes.AsSpan(0, signature.Length).SequenceEqual(signature);
}
