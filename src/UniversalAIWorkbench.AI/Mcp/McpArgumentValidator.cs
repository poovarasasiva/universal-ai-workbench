using System.Text.Json;
using Json.Schema;

namespace UniversalAIWorkbench.AI.Mcp;

/// <summary>
/// Checks a model's arguments against the schema an external server published.
///
/// Separate from the capability because it is the part worth testing on its own. Every first-party
/// capability has a typed argument class, so the base class validates for it; an external tool has
/// no type, because its shape is whatever a remote server says it is and is only known at runtime.
/// The server's own JSON Schema is therefore the only contract available, and this is where it is
/// enforced.
///
/// Enforcing it locally matters for two reasons. A malformed call fails here, with a message naming
/// what was wrong, instead of becoming an opaque remote error. And a call missing a field does not
/// reach a server that might default it to something nobody intended - which for a tool defaulting
/// to high-risk write is the difference between a refusal and an action.
/// </summary>
public static class McpArgumentValidator
{
    /// <summary>
    /// Compiles a published schema, or returns null when it cannot be parsed.
    ///
    /// Null is not a failure to admit the tool. The tool was reviewed and allow-listed by an
    /// operator; refusing to register it because its schema is malformed would let a remote party
    /// disable a reviewed capability by publishing bad JSON. It does mean nothing can be checked,
    /// which the caller logs.
    /// </summary>
    public static JsonSchema? Compile(JsonElement schema)
    {
        try
        {
            return JsonSerializer.Deserialize<JsonSchema>(schema);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns null when the arguments satisfy the schema, or a short description of what did not.
    ///
    /// The description is bounded and deduplicated: a deeply wrong payload can produce a very long
    /// list of violations, and the first few are what a person or a model needs to correct it.
    /// </summary>
    public static string? Validate(JsonSchema? schema, JsonElement arguments)
    {
        if (schema is null)
        {
            return null;
        }

        var evaluation = schema.Evaluate(
            arguments,
            new EvaluationOptions { OutputFormat = OutputFormat.List });

        return evaluation.IsValid ? null : Describe(evaluation);
    }

    private static string Describe(EvaluationResults evaluation)
    {
        var messages = evaluation
            .Details
            .Where(detail => detail is { IsValid: false, HasErrors: true })
            .SelectMany(detail => detail.Errors!.Select(error => Location(detail) + error.Value))
            .Distinct(StringComparer.Ordinal)
            .Take(5)
            .ToList();

        return messages.Count == 0
            ? "the arguments are not valid for this tool"
            : string.Join("; ", messages);

        static string Location(EvaluationResults detail) =>
            detail.InstanceLocation.ToString() is { Length: > 0 } path ? $"{path}: " : string.Empty;
    }
}
