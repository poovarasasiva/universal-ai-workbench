using System.Text.Json;
using FluentAssertions;
using UniversalAIWorkbench.AI.Mcp;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Mcp;

/// <summary>
/// The contract with an external MCP server.
///
/// A first-party capability has a typed argument class, so the base class validates for it. An
/// external tool has no type - its shape is whatever a remote server declares at runtime - so the
/// server's published schema is the only contract there is, and this is where it is enforced.
///
/// This matters more than it looks. External tools default to high-risk write, so the difference
/// between rejecting a malformed call and forwarding it is the difference between a refusal and an
/// action nobody specified.
/// </summary>
public class McpArgumentValidatorTests
{
    private const string OrderSchema =
        """
        {
          "type": "object",
          "properties": {
            "orderCode": { "type": "string" },
            "quantity": { "type": "integer" }
          },
          "required": ["orderCode"],
          "additionalProperties": false
        }
        """;

    [Fact]
    public void ArgumentsMatchingTheSchemaPass()
    {
        Validate(OrderSchema, """{ "orderCode": "ORD-1001", "quantity": 2 }""")
            .Should().BeNull();
    }

    [Fact]
    public void AMissingRequiredFieldIsRefused()
    {
        // The case that matters most: without local validation this reaches the server, which may
        // default the missing field to something nobody intended.
        var problem = Validate(OrderSchema, """{ "quantity": 2 }""");

        problem.Should().NotBeNull();
    }

    [Fact]
    public void AWrongTypeIsRefused()
    {
        Validate(OrderSchema, """{ "orderCode": "ORD-1001", "quantity": "two" }""")
            .Should().NotBeNull();
    }

    [Fact]
    public void AnUndeclaredFieldIsRefusedWhenTheSchemaSaysSo()
    {
        // A model inventing an extra argument is exactly the kind of thing that should not be
        // forwarded to a tool that changes something.
        Validate(OrderSchema, """{ "orderCode": "ORD-1001", "force": true }""")
            .Should().NotBeNull();
    }

    [Fact]
    public void TheProblemDescriptionSaysWhereItWentWrong()
    {
        // A refusal nobody can act on is barely better than the remote error it replaced. The
        // message is what lets the next attempt be different rather than identical.
        var problem = Validate(OrderSchema, """{ "orderCode": 42 }""");

        problem.Should().NotBeNullOrWhiteSpace();
        problem!.Length.Should().BeLessThan(600, because: "a bounded message stays readable");
    }

    [Fact]
    public void AnUnparseableSchemaValidatesNothingRatherThanRefusingEverything()
    {
        // A remote party must not be able to disable an operator-approved capability by publishing
        // a broken schema. The tool stays admitted; it simply cannot be checked locally, which the
        // capability logs when it compiles.
        var schema = McpArgumentValidator.Compile(
            JsonDocument.Parse(""" "not-a-schema-object" """).RootElement);

        McpArgumentValidator.Validate(schema, JsonDocument.Parse("{}").RootElement)
            .Should().BeNull();
    }

    [Fact]
    public void AnEmptySchemaAcceptsAnything()
    {
        // An empty schema is a valid JSON Schema meaning "no constraints". Treating it as a
        // rejection would break tools that genuinely take free-form input.
        Validate("{}", """{ "anything": true }""").Should().BeNull();
    }

    private static string? Validate(string schemaJson, string argumentsJson)
    {
        var schema = McpArgumentValidator.Compile(JsonDocument.Parse(schemaJson).RootElement);
        schema.Should().NotBeNull(because: "the test's own schema must be well formed");

        return McpArgumentValidator.Validate(
            schema, JsonDocument.Parse(argumentsJson).RootElement);
    }
}
