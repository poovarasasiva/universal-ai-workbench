using FluentAssertions;
using UniversalAIWorkbench.Application.Guardrails;
using UniversalAIWorkbench.Domain.Common;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Guardrails;

/// <summary>
/// These cases come from an actual observed failure: a model too small to support native tool
/// calling emitted function-call JSON as prose, and it was served to the caller as an answer.
/// </summary>
public class OutputGuardrailTests
{
    [Fact]
    public void RejectsLeakedToolCallSyntax()
    {
        const string leaked =
            """
            }
            {"type":"function","function":{"name":"get_customer_orders","parameters":{"customerCode":"CUST-1001"}}}
            """;

        var result = OutputGuardrail.Validate(leaked);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("output.tool_call_leaked");
    }

    [Fact]
    public void RejectsLeakedToolCallUsingNameAndArguments()
    {
        var result = OutputGuardrail.Validate(
            """{"name":"search_incidents","arguments":{"component":"auth-service"}}""");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("output.tool_call_leaked");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n  ")]
    public void RejectsEmptyOutput(string? answer)
    {
        var result = OutputGuardrail.Validate(answer);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.DependencyUnavailable);
    }

    [Fact]
    public void AllowsAnOrdinaryAnswer()
    {
        var result = OutputGuardrail.Validate("Order ORD-1001 was delivered on Tuesday.");

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be("Order ORD-1001 was delivered on Tuesday.");
    }

    [Fact]
    public void AllowsAnAnswerThatLegitimatelyDiscussesJsonAndFunctions()
    {
        // The guard must not fire on ordinary content. A guardrail that rejects valid answers
        // gets turned off, and then it protects nothing at all.
        const string answer =
            """
            The payload is a JSON object such as {"orderCode": "ORD-1001"}. The function that
            handles it validates the code before querying.
            """;

        OutputGuardrail.Validate(answer).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void AllowsAnAnswerQuotingAToolResult()
    {
        const string answer =
            """
            The tool returned {"status":"ok","data":{"orderCode":"ORD-1001","status":"Delivered"}},
            so the order has been delivered.
            """;

        OutputGuardrail.Validate(answer).IsSuccess.Should().BeTrue();
    }
}
