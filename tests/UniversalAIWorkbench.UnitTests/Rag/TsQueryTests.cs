using FluentAssertions;
using UniversalAIWorkbench.Infrastructure.Persistence;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Rag;

/// <summary>
/// Turning a question into a tsquery.
///
/// Written after the lexical side of hybrid retrieval returned nothing at all, for every
/// natural-language question, while looking entirely implemented. `plainto_tsquery` ANDs its terms,
/// so "What does error code ZX88291 mean?" became `'error' &amp; 'code' &amp; 'zx88291' &amp; 'mean'`
/// - which a runbook containing the first three but not the fourth does not satisfy.
///
/// AND is right for a filter and wrong for a search. A candidate set wants documents matching *some*
/// of the question, ranked by how well, and `ts_rank` already does the ranking.
/// </summary>
public class TsQueryTests
{
    [Fact]
    public void TermsAreOredRatherThanAnded()
    {
        // The bug. A question whose every word must appear is not a search.
        LexicalSearchStore.Searchable("What does error code ZX88291 mean?")
            .Should().Contain("|").And.NotContain("&");
    }

    [Fact]
    public void AnIdentifierSurvivesIntact()
    {
        // The whole reason lexical retrieval exists: an error code is exactly the token a customer
        // quotes verbatim and an embedding blurs.
        LexicalSearchStore.Searchable("error code ZX88291")
            .Should().Contain("zx88291");
    }

    [Theory]
    [InlineData("drop table users; --")]
    [InlineData("foo & bar | baz ! qux")]
    [InlineData("unbalanced ( parens")]
    [InlineData("colon:operator and <-> phrase")]
    public void TsQueryOperatorsCannotReachThePredicate(string hostile)
    {
        // tsquery has its own syntax, and an unbalanced operator is an exception rather than a bad
        // search. Reducing every term to letters and digits means nothing a caller types can be
        // read as syntax.
        var built = LexicalSearchStore.Searchable(hostile);

        foreach (var operatorChar in new[] { "&", "!", "(", ")", ":", "<", ">", ";", "-" })
        {
            built.Should().NotContain(operatorChar, because: $"'{operatorChar}' means something to tsquery");
        }
    }

    [Fact]
    public void SingleCharactersAreDropped()
    {
        // They match a great deal and mean almost nothing, and an empty term is a syntax error
        // rather than a wasted one.
        LexicalSearchStore.Searchable("a b why")
            .Should().Be("why");
    }

    [Fact]
    public void NothingSearchableProducesAnEmptyQuery()
    {
        // The caller checks for this and skips the query entirely. Handing an empty string to
        // to_tsquery is an error, not an empty result.
        LexicalSearchStore.Searchable("?! ... -").Should().BeEmpty();
    }

    [Fact]
    public void DuplicateWordsAppearOnce()
    {
        LexicalSearchStore.Searchable("error error error code")
            .Should().Be("error | code");
    }

    [Fact]
    public void TheNumberOfTermsIsBounded()
    {
        // A pathological question should not produce a tsquery with a thousand branches.
        var many = string.Join(' ', Enumerable.Range(0, 200).Select(index => $"term{index}"));

        LexicalSearchStore.Searchable(many).Split(" | ").Should().HaveCount(24);
    }
}
