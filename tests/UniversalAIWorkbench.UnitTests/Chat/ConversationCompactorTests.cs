using FluentAssertions;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Domain.Entities;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Chat;

/// <summary>
/// Which past turns travel with the next request.
///
/// A thread grows without limit and a model's context does not, so something has to be dropped.
/// These pin down what, and - more importantly - what must never be sent in a state that reads as
/// something it is not.
/// </summary>
public class ConversationCompactorTests
{
    [Fact]
    public void KeepsEverythingWhenItFits()
    {
        var turns = Thread(("user", "one"), ("assistant", "two"), ("user", "three"));

        var kept = ConversationCompactor.Select(turns, maxCharacters: 1000, maxTurns: 100);

        kept.Select(turn => turn.Text).Should().Equal("one", "two", "three");
    }

    [Fact]
    public void KeepsTheMostRecentTurns_NotTheFirstOnes()
    {
        // Recency is what the next answer depends on. Keeping the oldest turns would preserve the
        // opening of a conversation and drop the part being discussed.
        var turns = Thread(
            ("user", "oldest"), ("assistant", "old"),
            ("user", "recent"), ("assistant", "newest"));

        var kept = ConversationCompactor.Select(turns, maxCharacters: 14, maxTurns: 100);

        kept.Select(turn => turn.Text).Should().Equal("recent", "newest");
    }

    [Fact]
    public void NeverTruncatesATurn()
    {
        // Half a question reads to the model as the whole question. One fewer turn is honest;
        // a clipped turn is misleading.
        var turns = Thread(
            ("user", "an opening question far too long to fit in the budget"),
            ("assistant", "a1"),
            ("user", "q2"));

        var kept = ConversationCompactor.Select(turns, maxCharacters: 10, maxTurns: 100);

        kept.Should().OnlyContain(turn => turn.Text.Length <= 10);
        kept.Should().NotContain(turn => turn.Text.StartsWith("an opening"));
    }

    [Fact]
    public void SendsAContiguousRunOfTurns_NeverASetWithGaps()
    {
        // When a turn does not fit, selection stops rather than skipping it to collect older ones
        // that would. A gap is the orphaned-answer problem generalised: the model would read two
        // exchanges as consecutive when something it cannot see happened between them.
        var turns = Thread(
            ("user", "q1"),
            ("assistant", "an answer far too long to fit in the budget"),
            ("user", "q3"));

        var kept = ConversationCompactor.Select(turns, maxCharacters: 10, maxTurns: 100);

        // q1 would fit on its own, and is still not sent: q2 sits between it and the new message.
        kept.Select(turn => turn.Text).Should().Equal("q3");
    }

    [Fact]
    public void DropsALeadingAssistantTurn_WhenItsQuestionWasDropped()
    {
        // The case that matters. An answer whose question fell off the front reads as a reply to
        // whatever the model sees before it, which is either nothing or the system prompt.
        var turns = Thread(
            ("user", "what is the order status?"),
            ("assistant", "delivered"),
            ("user", "thanks"));

        var kept = ConversationCompactor.Select(turns, maxCharacters: 15, maxTurns: 100);

        kept.Should().NotBeEmpty();
        kept[0].Role.Should().Be(ConversationRole.User);
        kept.Select(turn => turn.Text).Should().NotContain("delivered");
    }

    [Fact]
    public void HonoursTheTurnCap_EvenWhenTheBudgetAllowsMore()
    {
        var turns = Thread(
            ("user", "a"), ("assistant", "b"), ("user", "c"), ("assistant", "d"), ("user", "e"));

        var kept = ConversationCompactor.Select(turns, maxCharacters: 10_000, maxTurns: 3);

        kept.Should().HaveCount(3);
        kept.Select(turn => turn.Text).Should().Equal("c", "d", "e");
    }

    [Fact]
    public void MayKeepFewerTurnsThanTheCap_RatherThanLeadWithAnOrphanedAnswer()
    {
        // Worth stating because it looks like an off-by-one until you see why. The cap allows two
        // turns, the two most recent are an answer and the question after it, and that answer's
        // own question does not fit. Sending it would show the model an answer to a question it
        // cannot see. One honest turn beats two misleading ones.
        var turns = Thread(
            ("user", "a"), ("assistant", "b"), ("user", "c"), ("assistant", "d"), ("user", "e"));

        var kept = ConversationCompactor.Select(turns, maxCharacters: 10_000, maxTurns: 2);

        kept.Select(turn => turn.Text).Should().Equal("e");
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(10, 0)]
    public void ReturnsNothingWhenABudgetIsZero(int maxCharacters, int maxTurns)
    {
        var turns = Thread(("user", "one"), ("assistant", "two"));

        ConversationCompactor.Select(turns, maxCharacters, maxTurns).Should().BeEmpty();
    }

    [Fact]
    public void ReturnsNothingForAnEmptyThread() =>
        ConversationCompactor.Select([], 1000, 100).Should().BeEmpty();

    [Fact]
    public void TitleUsesTheOpeningMessage()
    {
        ConversationCompactor.TitleFrom("What is the status of ORD-1001?")
            .Should().Be("What is the status of ORD-1001?");
    }

    [Fact]
    public void TitleCutsAtAWordBoundary()
    {
        var title = ConversationCompactor.TitleFrom(
            "Please summarise every incident raised against the Fabrikam account this quarter",
            maxLength: 30);

        title.Should().EndWith("…");
        title.TrimEnd('…').Should().NotEndWith(" ");
        // The cut lands between words rather than through one.
        title.TrimEnd('…').Split(' ').Last().Should().BeOneOf("summarise", "every", "incident", "Please");
    }

    [Fact]
    public void TitleFlattensAPastedBlock()
    {
        // A pasted log would otherwise produce a title that is one line of a stack trace.
        var title = ConversationCompactor.TitleFrom("first line\nsecond line\nthird line", maxLength: 100);

        title.Should().Be("first line second line third line");
    }

    [Fact]
    public void TitleFallsBackWhenThereIsNothingToUse() =>
        ConversationCompactor.TitleFrom("   ").Should().Be("New conversation");

    private static List<ConversationMessage> Thread(params (string Role, string Text)[] turns)
    {
        var sequence = 0;

        return turns.Select(turn => new ConversationMessage
        {
            ConversationId = Guid.Empty,
            Sequence = ++sequence,
            Role = turn.Role == "assistant" ? ConversationRole.Assistant : ConversationRole.User,
            Text = turn.Text
        }).ToList();
    }
}
