using System.Text.RegularExpressions;

namespace UniversalAIWorkbench.Application.Security;

/// <summary>What was found. Never carries the matched text itself.</summary>
public enum PiiKind
{
    /// <summary>A payment card number that passes a Luhn check.</summary>
    PaymentCard = 0,

    /// <summary>An API key, bearer token or similar secret.</summary>
    Secret = 1,

    /// <summary>An email address.</summary>
    Email = 2,

    /// <summary>A telephone number.</summary>
    Phone = 3,

    /// <summary>An IBAN-shaped bank account number.</summary>
    BankAccount = 4
}

/// <param name="Kind">What sort of thing it is.</param>
/// <param name="Start">Where it begins, so a caller can mask it without re-scanning.</param>
/// <param name="Length">How long it is.</param>
public sealed record PiiMatch(PiiKind Kind, int Start, int Length);

/// <summary>
/// Finds personal and secret data in text, without a model.
///
/// Deterministic on purpose, and this is the governing principle rather than a performance
/// choice: whether a payment card number gets written to a database must not depend on how a
/// language model felt about a string that day. A detector that is occasionally wrong in a way
/// nobody can reproduce is worse than a blunt one whose rules can be read.
///
/// The rules are deliberately narrow. A pattern loose enough to catch every possible identifier
/// also catches order codes, product SKUs and timestamps - and a redactor that removes those makes
/// traces useless, which means somebody turns redaction off and then everything is stored. Being
/// precise about a few high-harm things beats being vague about many.
/// </summary>
public interface IPiiDetector
{
    /// <summary>Everything found, in the order it appears.</summary>
    IReadOnlyList<PiiMatch> Find(string? text);

    /// <summary>
    /// The text with the given kinds masked.
    /// </summary>
    /// <remarks>
    /// Masked rather than removed, and the kind is named in what replaces it, so a trace still
    /// shows that a card number was passed to the capability. "This argument held a card number"
    /// is the fact somebody debugging needs; the digits are the part that must not be kept.
    /// </remarks>
    string Redact(string? text, params PiiKind[] kinds);
}

/// <summary>
/// Regular expressions, a Luhn check, and nothing else.
/// </summary>
public sealed partial class PiiDetector : IPiiDetector
{
    /// <summary>
    /// What is masked when a caller does not say.
    ///
    /// Cards and secrets only. Emails and phone numbers are frequently the thing being looked up -
    /// "find the customer with this address" - so masking them by default would hide the very
    /// argument a trace exists to explain, and the person reading the trace already has access to
    /// the customer record. Cards and tokens are never a legitimate lookup key here, and keeping
    /// either is a liability whatever the caller's access.
    /// </summary>
    public static readonly PiiKind[] HighHarm = [PiiKind.PaymentCard, PiiKind.Secret];

    public IReadOnlyList<PiiMatch> Find(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var matches = new List<PiiMatch>();

        foreach (Match candidate in CardLike().Matches(text))
        {
            // The shape of a card number is common - an order reference, a phone number with the
            // spaces in the right places. Luhn is what separates a card from a coincidence, and
            // without it this redacts half the identifiers in the system.
            if (PassesLuhn(candidate.Value))
            {
                matches.Add(new PiiMatch(PiiKind.PaymentCard, candidate.Index, candidate.Length));
            }
        }

        Collect(matches, SecretLike().Matches(text), PiiKind.Secret);
        Collect(matches, EmailLike().Matches(text), PiiKind.Email);
        Collect(matches, IbanLike().Matches(text), PiiKind.BankAccount);

        foreach (Match candidate in PhoneLike().Matches(text))
        {
            // Skipped when it sits inside something already identified. A card number contains
            // digit runs that look like phone numbers, and reporting both would have a redactor
            // mask the same span twice and shift every later offset.
            if (!matches.Any(found => Overlaps(found, candidate.Index, candidate.Length)))
            {
                matches.Add(new PiiMatch(PiiKind.Phone, candidate.Index, candidate.Length));
            }
        }

        return matches.OrderBy(match => match.Start).ToList();
    }

    public string Redact(string? text, params PiiKind[] kinds)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var wanted = kinds.Length == 0 ? HighHarm : kinds;

        var found = Find(text)
            .Where(match => wanted.Contains(match.Kind))
            // Right to left, so masking one does not move the offsets of the others.
            .OrderByDescending(match => match.Start)
            .ToList();

        if (found.Count == 0)
        {
            return text;
        }

        var redacted = text;

        foreach (var match in found)
        {
            redacted = redacted[..match.Start]
                + $"[redacted:{match.Kind.ToString().ToLowerInvariant()}]"
                + redacted[(match.Start + match.Length)..];
        }

        return redacted;
    }

    private static void Collect(List<PiiMatch> matches, MatchCollection found, PiiKind kind)
    {
        foreach (Match candidate in found)
        {
            matches.Add(new PiiMatch(kind, candidate.Index, candidate.Length));
        }
    }

    private static bool Overlaps(PiiMatch match, int start, int length) =>
        start < match.Start + match.Length && match.Start < start + length;

    /// <summary>
    /// The Luhn checksum every payment card carries.
    ///
    /// Not a security measure - it is trivially satisfiable - but it is what makes the difference
    /// between "sixteen digits" and "a card number", and that difference decides whether order
    /// references survive redaction.
    /// </summary>
    private static bool PassesLuhn(string candidate)
    {
        var sum = 0;
        var second = false;

        for (var index = candidate.Length - 1; index >= 0; index--)
        {
            var character = candidate[index];

            if (!char.IsAsciiDigit(character))
            {
                continue;
            }

            var digit = character - '0';

            if (second)
            {
                digit *= 2;

                if (digit > 9)
                {
                    digit -= 9;
                }
            }

            sum += digit;
            second = !second;
        }

        return sum % 10 == 0;
    }

    // Timeouts on every pattern: these run over model output and tool results, which are exactly
    // the inputs an attacker influences, and a regex that can be made to backtrack forever is a
    // denial of service with extra steps.

    [GeneratedRegex(@"\b(?:\d[ -]?){12,18}\d\b", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex CardLike();

    /// <summary>
    /// Bearer tokens, and keys in the shape the common providers issue.
    ///
    /// Prefix-anchored rather than "any long random-looking string", because the latter matches
    /// hashes, ids and base64 payloads - all of which belong in a trace.
    /// </summary>
    [GeneratedRegex(
        @"\b(?:Bearer\s+[A-Za-z0-9._\-]{20,}|sk-[A-Za-z0-9]{16,}|ghp_[A-Za-z0-9]{20,}|xox[baprs]-[A-Za-z0-9-]{10,}|AKIA[0-9A-Z]{16})",
        RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 200)]
    private static partial Regex SecretLike();

    [GeneratedRegex(
        @"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b",
        RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailLike();

    [GeneratedRegex(@"\b[A-Z]{2}\d{2}[A-Z0-9]{11,26}\b", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex IbanLike();

    /// <summary>
    /// Phone numbers, only in the forms that are unambiguous.
    ///
    /// Requires either an international prefix or separators. A bare run of ten digits is as likely
    /// to be an identifier as a phone number, and guessing wrong in that direction redacts the
    /// contents of the system.
    /// </summary>
    [GeneratedRegex(
        @"(?:\+\d{1,3}[ -]?)?(?:\(\d{2,4}\)[ -]?|\d{2,4}[ -])\d{3,4}[ -]?\d{3,4}\b",
        RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex PhoneLike();
}
