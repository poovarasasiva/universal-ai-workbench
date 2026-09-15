using FluentAssertions;
using UniversalAIWorkbench.Application.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Chat;

/// <summary>
/// What the platform accepts as an image.
///
/// Every check here is on the decoded bytes or an allow-list, never on what the caller said the
/// data is. A declared media type is a claim, and it travels straight into a provider request.
/// </summary>
public class AttachmentGuardrailTests
{
    // A one-pixel PNG. Small enough to inline, and a real file rather than invented bytes, so the
    // magic-number check is exercised against something that would actually decode.
    private const string TinyPng =
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    [Fact]
    public void NoImagesIsAlwaysFine()
    {
        // Including when the feature is off. A text-only request must not start failing because a
        // deployment has no vision model.
        Guardrail(enabled: false).Validate([]).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void ImagesAreRefusedWhenTheDeploymentHasNoVisionModel()
    {
        // Refused here rather than at the model call. Accepting an image and failing later spends
        // a round trip to say something knowable up front, and surfaces as a provider error the
        // caller cannot act on.
        var result = Guardrail(enabled: false).Validate([Png()]);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("attachment.disabled");
        result.Error.Message.Should().Contain("vision");
    }

    [Fact]
    public void AValidImageIsAccepted()
    {
        var result = Guardrail().Validate([Png()]);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().ContainSingle();
        result.Value[0].MediaType.Should().Be("image/png");
        result.Value[0].Bytes.Should().NotBeEmpty();
    }

    [Fact]
    public void TooManyImagesAreRefused()
    {
        var result = Guardrail(maxImages: 2).Validate([Png(), Png(), Png()]);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("attachment.too_many");
    }

    [Fact]
    public void AnUnlistedMediaTypeIsRefused()
    {
        // SVG is deliberately not accepted: it is a document that can carry script and external
        // references, not an image, and no vision model needs it.
        var result = Guardrail().Validate([Png() with { MediaType = "image/svg+xml" }]);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("attachment.type_not_allowed");
    }

    [Fact]
    public void ContentThatIsNotTheDeclaredFormatIsRefused()
    {
        // The check that matters. Trusting the label is how something that is not an image reaches
        // a decoder - and a mislabelled file fails at the provider in a way that reads as a
        // platform fault.
        var notAnImage = Convert.ToBase64String("<?xml version=\"1.0\"?><svg/>"u8.ToArray());

        var result = Guardrail().Validate([Png() with { Data = notAnImage }]);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("attachment.type_mismatch");
    }

    [Fact]
    public void SizeIsMeasuredOnTheDecodedBytes()
    {
        // Base64 inflates by about a third. A limit applied to the encoded string would let a
        // caller through with noticeably more data than the limit claims to allow.
        var raw = Convert.FromBase64String(TinyPng);

        // A cap between the decoded size and the encoded size: passes only if the decoded length
        // is what gets measured.
        var cap = raw.Length + 1;

        var lenient = Guardrail(maxBytes: cap);
        lenient.Validate([Png()]).IsSuccess.Should().BeTrue();

        var strict = Guardrail(maxBytes: raw.Length - 1);
        var result = strict.Validate([Png()]);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("attachment.too_large");
    }

    [Fact]
    public void DataThatIsNotBase64IsRefused()
    {
        var result = Guardrail().Validate([Png() with { Data = "not base64 at all !!" }]);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("attachment.not_base64");
    }

    [Fact]
    public void AnEmptyImageIsRefused()
    {
        var result = Guardrail().Validate([Png() with { Data = string.Empty }]);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("attachment.empty");
    }

    private static ImageAttachment Png() => new()
    {
        Data = TinyPng,
        MediaType = "image/png",
        Name = "pixel.png"
    };

    private static AttachmentGuardrail Guardrail(
        bool enabled = true, int maxImages = 4, int maxBytes = 4 * 1024 * 1024) =>
        new(new StaticOptionsMonitor<MultimodalOptions>(new MultimodalOptions
        {
            Enabled = enabled,
            MaxImages = maxImages,
            MaxBytes = maxBytes
        }));
}
