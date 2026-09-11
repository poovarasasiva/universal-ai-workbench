using System.Text.Json;
using FluentAssertions;
using UniversalAIWorkbench.Application.Approvals;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Approvals;

/// <summary>
/// The hash is what binds an approval to one specific action. Two properties matter, and they pull
/// in opposite directions: the same logical arguments must always hash the same (or an approval
/// fails against its own action), and any real change must change the hash (or substitution goes
/// undetected).
/// </summary>
public class ArgumentsHasherTests
{
    [Fact]
    public void SameArgumentsHashIdentically_RegardlessOfPropertyOrder()
    {
        var first = Hash("""{"orderCode":"ORD-1001","reason":"duplicate"}""");
        var second = Hash("""{"reason":"duplicate","orderCode":"ORD-1001"}""");

        second.Should().Be(first);
    }

    [Fact]
    public void SameArgumentsHashIdentically_RegardlessOfWhitespace()
    {
        var compact = Hash("""{"orderCode":"ORD-1001"}""");
        var spaced = Hash("{\n  \"orderCode\" :  \"ORD-1001\"\n}");

        spaced.Should().Be(compact);
    }

    [Fact]
    public void ADifferentValueChangesTheHash()
    {
        // The substitution case: approving one order must not authorise another.
        Hash("""{"orderCode":"ORD-1005"}""")
            .Should().NotBe(Hash("""{"orderCode":"ORD-1001"}"""));
    }

    [Fact]
    public void AnAddedPropertyChangesTheHash()
    {
        // Smuggling an extra argument past an approval must not be possible.
        Hash("""{"orderCode":"ORD-1001"}""")
            .Should().NotBe(Hash("""{"orderCode":"ORD-1001","force":true}"""));
    }

    [Fact]
    public void ArrayOrderIsSignificant()
    {
        // Unlike object properties, array order carries meaning - "delete A then B" is not
        // interchangeable with "delete B then A" - so reordering must change the hash.
        Hash("""{"codes":["A","B"]}""")
            .Should().NotBe(Hash("""{"codes":["B","A"]}"""));
    }

    [Fact]
    public void NestedObjectsAreCanonicalisedToo()
    {
        var first = Hash("""{"outer":{"b":2,"a":1}}""");
        var second = Hash("""{"outer":{"a":1,"b":2}}""");

        second.Should().Be(first);
    }

    [Fact]
    public void DistinguishesAStringFromANumber()
    {
        // "1001" and 1001 are different arguments and must not share an approval.
        Hash("""{"id":"1001"}""").Should().NotBe(Hash("""{"id":1001}"""));
    }

    [Fact]
    public void ProducesAStableHexDigest()
    {
        var hash = Hash("""{"orderCode":"ORD-1001"}""");

        hash.Should().HaveLength(64);
        hash.Should().MatchRegex("^[0-9a-f]{64}$");
    }

    private static string Hash(string json) =>
        ArgumentsHasher.Hash(JsonSerializer.Deserialize<JsonElement>(json));
}
