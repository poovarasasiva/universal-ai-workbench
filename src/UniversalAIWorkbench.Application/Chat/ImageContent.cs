using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Chat;

/// <summary>
/// An image attached to a question.
///
/// Carried as bytes rather than a URL, deliberately. A URL would make the model's input something
/// the platform fetches on command from an address a caller supplies - which is server-side request
/// forgery with extra steps, and this codebase already has three layers of defence against exactly
/// that for the one capability allowed to reach the internet. An upload has no such question to
/// answer: the bytes are already here.
/// </summary>
public sealed record ImageAttachment
{
    /// <summary>Raw bytes, base64 encoded in transit.</summary>
    [Required]
    public required string Data { get; init; }

    /// <summary>
    /// Media type, checked against an allow-list rather than trusted.
    ///
    /// A caller-declared content type is a claim, not a fact, and the value travels straight into
    /// a provider request.
    /// </summary>
    [Required]
    public required string MediaType { get; init; }

    /// <summary>Optional caption, so an answer can refer to the right image when several are sent.</summary>
    [StringLength(200)]
    public string? Name { get; init; }
}

/// <summary>
/// What the platform accepts as an image, and how much of it.
/// </summary>
public sealed class MultimodalOptions
{
    public const string SectionName = "Multimodal";

    /// <summary>
    /// Off by default, and the default is honest rather than cautious: no vision model is
    /// configured in the local profile, so turning this on without one would accept an image and
    /// then fail at the model call - a worse experience than refusing up front with a reason.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>Images per request. More than a handful is a document, not a question.</summary>
    [Range(1, 10)] public int MaxImages { get; set; } = 4;

    /// <summary>
    /// Size cap per image, in bytes.
    ///
    /// Applied to the decoded bytes, not the base64 string. Checking the encoded length would let
    /// a caller through with a third more data than the limit says.
    /// </summary>
    [Range(1024, 20 * 1024 * 1024)] public int MaxBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>
    /// Accepted media types.
    ///
    /// An allow-list because the value is caller-supplied and goes into a provider request. SVG is
    /// deliberately absent: it is a document that can carry script and external references, not an
    /// image, and no vision model needs it.
    /// </summary>
    public IList<string> AllowedMediaTypes { get; set; } =
    [
        "image/png",
        "image/jpeg",
        "image/webp",
        "image/gif"
    ];
}
