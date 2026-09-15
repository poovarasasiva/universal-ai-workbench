using System.Text.Json;
using System.Text.Json.Serialization;

using UniversalAIWorkbench.Application.Evaluation;

namespace UniversalAIWorkbench.AIEvaluationTests;

/// <summary>What a dataset must clear, and what it scored when the bar was set.</summary>
public sealed record DatasetBaseline
{
    [JsonPropertyName("threshold")] public double Threshold { get; init; }
    [JsonPropertyName("measured")] public double Measured { get; init; }
    [JsonPropertyName("note")] public string? Note { get; init; }
}

/// <summary>
/// The recorded baseline, read from <c>tests/evals/baseline.json</c>.
///
/// Thresholds used to be constants in test code. Moving them into data next to the datasets makes
/// re-baselining a visible act: it arrives in review as a changed number with its reason beside
/// it, rather than as an edited constant that reads like a refactor.
///
/// Loaded once. The file is small and does not change while a run is in progress.
/// </summary>
public static class EvalBaseline
{
    private static readonly Lazy<Baseline> Loaded = new(Read);

    public static IReadOnlyDictionary<string, DatasetBaseline> Datasets => Loaded.Value.Datasets;

    public static DatasetBaseline For(string dataset) =>
        Datasets.TryGetValue(dataset, out var baseline)
            ? baseline
            : throw new InvalidOperationException(
                $"No baseline for dataset '{dataset}'. Every dataset needs one in "
                + "tests/evals/baseline.json - a suite that runs without a bar to clear proves "
                + "only that it ran.");

    private static Baseline Read()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "evals", "baseline.json");

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"The evaluation baseline is missing at '{path}'. It lives in tests/evals and is "
                + "copied to the output directory.", path);
        }

        var baseline = JsonSerializer.Deserialize<Baseline>(
            File.ReadAllText(path),
            new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                ReadCommentHandling = JsonCommentHandling.Skip
            });

        return baseline ?? throw new InvalidOperationException("The evaluation baseline is empty.");
    }

    private sealed record Baseline
    {
        [JsonPropertyName("datasets")]
        public Dictionary<string, DatasetBaseline> Datasets { get; init; } = [];
    }
}
