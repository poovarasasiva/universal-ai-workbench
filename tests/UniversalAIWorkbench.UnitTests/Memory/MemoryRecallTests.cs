using FluentAssertions;
using UniversalAIWorkbench.Application.Memory;
using UniversalAIWorkbench.Domain.Entities;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Memory;

/// <summary>
/// How a memory is chosen for a turn.
///
/// The isolation rule - a user-scoped memory reaches that user and no other - is a database query
/// and is proved live against Postgres. These cover the ranking, which is the part that decides
/// which of a person's own memories they actually see.
/// </summary>
public class MemoryRecallTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 15, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AMemoryThatMatchesTheQuestionBeatsANewerOneThatDoesNot()
    {
        // The whole point of ranking. Recency alone would push whatever happened to be written last
        // in front of the thing the person is actually asking about.
        var relevant = MemoryRecall.Score(
            "Prefers metric units for all measurements", "what units should measurements use",
            Now.AddDays(-90), Now);

        var recent = MemoryRecall.Score(
            "Works in the Frankfurt office", "what units should measurements use",
            Now.AddMinutes(-5), Now);

        relevant.Should().BeGreaterThan(recent);
    }

    [Fact]
    public void AmongEqualMatchesTheNewerOneWins()
    {
        // Recency breaks ties, because among memories that match equally the newer is likelier to
        // still be true.
        var newer = MemoryRecall.Score("Prefers short answers", "answers", Now.AddDays(-1), Now);
        var older = MemoryRecall.Score("Prefers short answers", "answers", Now.AddDays(-300), Now);

        newer.Should().BeGreaterThan(older);
    }

    [Fact]
    public void WithNothingToMatchAgainstItIsPurelyRecency()
    {
        // The opening turn of a thread, or a listing. Newer is the only defensible order when there
        // is no question to compare to.
        var newer = MemoryRecall.Score("anything at all", null, Now.AddDays(-1), Now);
        var older = MemoryRecall.Score("anything at all", null, Now.AddDays(-100), Now);

        newer.Should().BeGreaterThan(older);
    }

    [Fact]
    public void ShortWordsDoNotCountAsMatches()
    {
        // "the", "is" and "a" appear in nearly every memory and mean nothing. Counting them would
        // score every memory equally against every question, which is the same as not ranking.
        var noise = MemoryRecall.Score(
            "The order is for a customer", "the is a for", Now.AddDays(-10), Now);

        var recencyOnly = MemoryRecall.Score(
            "The order is for a customer", null, Now.AddDays(-10), Now);

        noise.Should().Be(recencyOnly);
    }

    [Fact]
    public void MatchingIsCaseAndPunctuationInsensitive()
    {
        // A person does not type their question the way the memory was written.
        MemoryRecall.Score("Prefers METRIC units.", "metric", Now, Now)
            .Should().BeGreaterThan(1);
    }

    [Fact]
    public void MoreOverlapScoresHigher()
    {
        var strong = MemoryRecall.Score(
            "Prefers metric units and short answers", "metric units short", Now, Now);

        var weak = MemoryRecall.Score(
            "Prefers metric units and short answers", "metric", Now, Now);

        strong.Should().BeGreaterThan(weak);
    }

    [Fact]
    public void RetentionDiffersByKindAndFactsExpireBeforePreferences()
    {
        // Deliberate, and the direction matters. A wrong preference is mildly annoying; a wrong
        // fact about somebody's situation is repeated back as though the platform knows it.
        var options = new MemoryOptions();

        options.RetentionDaysFor(MemoryKind.Fact)
            .Should().BeLessThan(options.RetentionDaysFor(MemoryKind.Preference));

        options.RetentionDaysFor(MemoryKind.Episode)
            .Should().BeLessThan(options.RetentionDaysFor(MemoryKind.Fact));
    }

    [Fact]
    public void MemoryIsOffByDefault()
    {
        // Turning it on changes what the deployment is: it starts keeping statements about people
        // between sessions. That should be a decision, not a default.
        new MemoryOptions().Enabled.Should().BeFalse();
    }
}
