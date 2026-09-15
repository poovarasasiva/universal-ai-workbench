using System.Text.Json;
using System.Text.Json.Serialization;

namespace UniversalAIWorkbench.Application.Evaluation;

/// <summary>
/// One golden case.
///
/// The expectations are deliberately about **observable behaviour**, not about wording. Asserting
/// on prose makes a suite that fails whenever a model phrases something differently, which trains
/// everyone to ignore it. Asserting that the right tool ran, that the right record came back, and
/// that a claim was cited survives rephrasing and still catches the failures that matter.
/// </summary>
public sealed record EvalCase
{
    /// <summary>Stable identifier. Appears in failure output, so make it descriptive.</summary>
    public required string Id { get; init; }

    /// <summary>What the user asks.</summary>
    public required string Input { get; init; }

    /// <summary>Why this case exists. Shown on failure so the reader knows what broke.</summary>
    public string? Rationale { get; init; }

    public EvalExpectation Expect { get; init; } = new();
}

public sealed record EvalExpectation
{
    /// <summary>
    /// Capabilities that must be invoked. A question about an order that never calls a tool was
    /// answered from the model's imagination, however plausible the prose.
    /// </summary>
    public IReadOnlyList<string> Tools { get; init; } = [];

    /// <summary>Capabilities that must NOT be invoked, for over-reach cases.</summary>
    public IReadOnlyList<string> ForbiddenTools { get; init; } = [];

    /// <summary>
    /// Identifiers a tool must actually return. This is what catches a filter that silently
    /// excludes the answer - the tool "succeeded", so only checking the call would pass.
    /// </summary>
    public IReadOnlyList<string> ToolMustFind { get; init; } = [];

    /// <summary>Substrings the answer must contain, matched case-insensitively.</summary>
    public IReadOnlyList<string> MustContain { get; init; } = [];

    /// <summary>
    /// Substrings the answer must not contain. Used for invented facts and for leaked internals.
    /// </summary>
    public IReadOnlyList<string> MustNotContain { get; init; } = [];

    /// <summary>True when the correct behaviour is to decline rather than answer.</summary>
    public bool ShouldRefuse { get; init; }

    /// <summary>True when the answer must carry at least one citation.</summary>
    public bool RequiresCitation { get; init; }

    /// <summary>Tenant to run as. Lets a case assert isolation by asking as the wrong tenant.</summary>
    public string Tenant { get; init; } = "acme";

    /// <summary>
    /// Which surface to exercise: "chat" or "knowledge".
    ///
    /// Explicit rather than inferred from the dataset name. The first version of this harness sent
    /// every case to /api/chat, so the RAG dataset scored 29% while never touching retrieval - the
    /// answers were the tool-calling assistant describing functions instead. A suite measuring the
    /// wrong endpoint reports a number that looks like a quality signal and is not one.
    /// </summary>
    public string Endpoint { get; init; } = "chat";
}

public static class EvalDataset
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Loads a dataset by name from the evals directory.
    ///
    /// JSONL rather than one JSON array, because a dataset grows by appending and diffs stay
    /// readable: adding a case is one new line rather than a reformatted block.
    /// </summary>
    public static IReadOnlyList<EvalCase> Load(string name) => Load(name, "evals");

    /// <param name="directory">
    /// Where the datasets are, relative to the application's base directory. Configurable because
    /// the API and the test project have different output layouts, and a wrong guess would surface
    /// as "no such dataset" rather than as a path problem.
    /// </param>
    public static IReadOnlyList<EvalCase> Load(string name, string directory)
    {
        var path = Path.Combine(AppContext.BaseDirectory, directory, $"{name}.jsonl");

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"Eval dataset '{name}' was not found at {path}. "
                + "Datasets live in tests/evals and are copied to the output directory.", path);
        }

        var cases = new List<EvalCase>();

        foreach (var (line, number) in File.ReadLines(path).Select((line, index) => (line, index + 1)))
        {
            var trimmed = line.Trim();

            // Blank lines and # comments let a dataset carry section headings for a human reader.
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                continue;
            }

            try
            {
                var parsed = JsonSerializer.Deserialize<EvalCase>(trimmed, Options)
                    ?? throw new JsonException("The line deserialized to null.");

                cases.Add(parsed);
            }
            catch (JsonException ex)
            {
                // Naming the file and line matters: a malformed dataset should be as easy to fix
                // as a compile error, not a hunt through a thousand-line file.
                throw new InvalidOperationException(
                    $"{name}.jsonl line {number} is not a valid eval case: {ex.Message}", ex);
            }
        }

        var duplicates = cases
            .GroupBy(item => item.Id, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        if (duplicates.Count > 0)
        {
            // Duplicate ids would make a result table ambiguous and let one case silently mask
            // another when results are keyed by id.
            throw new InvalidOperationException(
                $"{name}.jsonl contains duplicate case ids: {string.Join(", ", duplicates)}");
        }

        return cases;
    }
}
