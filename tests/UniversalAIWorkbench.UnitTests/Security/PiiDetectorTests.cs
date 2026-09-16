using FluentAssertions;
using UniversalAIWorkbench.Application.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Security;

/// <summary>
/// Finding personal data without a model.
///
/// Most of these tests are about what must NOT be detected. A redactor that catches everything is
/// easy and useless: it removes the order codes and identifiers a trace exists to explain, somebody
/// notices traces have become unreadable, and they turn redaction off - at which point the card
/// numbers are stored too. Precision about a few things beats vagueness about many.
/// </summary>
public class PiiDetectorTests
{
    private readonly PiiDetector _detector = new();

    [Theory]
    // Test card numbers published by the card networks for exactly this purpose.
    [InlineData("4111111111111111")]
    [InlineData("4111 1111 1111 1111")]
    [InlineData("5500-0000-0000-0004")]
    public void FindsAPaymentCard(string card)
    {
        _detector.Find($"charge the card {card} please")
            .Should().ContainSingle(match => match.Kind == PiiKind.PaymentCard);
    }

    [Theory]
    [InlineData("ORD-1005")]
    [InlineData("order 1234567890123456 was placed")]   // sixteen digits, fails Luhn
    [InlineData("2026-09-16T07:31:03")]
    [InlineData("invoice 300123456789")]
    public void DoesNotMistakeAnIdentifierForACard(string text)
    {
        // The Luhn check is what separates "sixteen digits" from "a card number". Without it this
        // redacts half the identifiers in the system, and the trace store stops being worth
        // switching on.
        _detector.Find(text)
            .Should().NotContain(match => match.Kind == PiiKind.PaymentCard);
    }

    [Theory]
    [InlineData("Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9")]
    [InlineData("sk-abcdef1234567890abcdef")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz012345")]
    [InlineData("AKIAIOSFODNN7EXAMPLE")]
    public void FindsASecret(string secret)
    {
        _detector.Find($"the header was {secret}")
            .Should().Contain(match => match.Kind == PiiKind.Secret);
    }

    [Fact]
    public void DoesNotTreatEveryLongStringAsASecret()
    {
        // Hashes, ids and base64 payloads all look random and all belong in a trace. Anchoring on
        // the prefixes real providers issue is what keeps this from matching them.
        _detector.Find("sha256 e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
            .Should().NotContain(match => match.Kind == PiiKind.Secret);
    }

    [Fact]
    public void RedactsCardsAndSecretsButLeavesTheRestReadable()
    {
        // The default, and the reason for it: a trace that hides what was looked up explains
        // nothing. The email is the argument; the card is the liability.
        var text = "refund order ORD-1005 for alice@acme.test on card 4111111111111111";

        var redacted = _detector.Redact(text);

        redacted.Should().Contain("ORD-1005");
        redacted.Should().Contain("alice@acme.test");
        redacted.Should().NotContain("4111111111111111");
        redacted.Should().Contain("[redacted:paymentcard]");
    }

    [Fact]
    public void SaysWhatItRemovedRatherThanJustRemovingIt()
    {
        // "This argument held a card number" is the fact somebody debugging needs. Silent deletion
        // leaves them unable to tell a redaction from a capability that was called with nothing.
        _detector.Redact("card 4111111111111111")
            .Should().Be("card [redacted:paymentcard]");
    }

    [Fact]
    public void RedactsEveryOccurrenceWithoutCorruptingTheRest()
    {
        // Masking shifts every offset after it, so this is where an off-by-one shows up as half a
        // card number surviving.
        var redacted = _detector.Redact(
            "first 4111111111111111 then ORD-9 then 5500000000000004 end");

        redacted.Should().NotContain("4111");
        redacted.Should().NotContain("5500");
        redacted.Should().Contain("ORD-9");
        redacted.Should().EndWith("end");
    }

    [Fact]
    public void CanBeAskedToRedactMore()
    {
        var redacted = _detector.Redact("mail alice@acme.test", PiiKind.Email);

        redacted.Should().Be("mail [redacted:email]");
    }

    [Fact]
    public void FindsNothingInOrdinaryText()
    {
        _detector.Find("cancel order ORD-1005 because the customer changed their mind")
            .Should().BeEmpty();
    }

    [Fact]
    public void HandlesNothingAtAll()
    {
        _detector.Find(null).Should().BeEmpty();
        _detector.Redact(null).Should().BeEmpty();
        _detector.Redact("").Should().BeEmpty();
    }

    [Fact]
    public void DoesNotReportTheSameSpanTwice()
    {
        // A card number contains digit runs that look like phone numbers. Reporting both would
        // have the redactor mask one span twice and shift every later offset.
        var matches = _detector.Find("card 4111 1111 1111 1111");

        matches.Should().ContainSingle();
        matches[0].Kind.Should().Be(PiiKind.PaymentCard);
    }
}
