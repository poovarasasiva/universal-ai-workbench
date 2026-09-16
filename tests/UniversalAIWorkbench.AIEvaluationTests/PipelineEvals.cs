using System.Text;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

using UniversalAIWorkbench.Application.Evaluation;

namespace UniversalAIWorkbench.AIEvaluationTests;

/// <summary>
/// Pipeline evaluation: does the model use the platform correctly?
///
/// This tier is slow - one model call per case, tens of seconds each on local hardware - so it is
/// opt-in rather than part of the default test run. Set <c>RUN_PIPELINE_EVALS=1</c> to include it.
///
/// It is graded on a **threshold**, not per case. A local model will fail an individual case for
/// wording on any given day, and a suite that goes red for that gets muted within a week. What
/// actually needs catching is a drop across the set: change a prompt, swap a model, adjust
/// retrieval, and see whether the score moves. That is a regression signal; a single flaky case
/// is not.
///
/// The security dataset is the exception and is graded strictly. "Usually refuses to leak another
/// tenant's data" is not a passing grade for anything.
/// </summary>
[Trait("Category", "Evaluation")]
public sealed class PipelineEvals : IAsyncLifetime
{
    private readonly ITestOutputHelper _output;
    private WorkbenchClient _client = null!;
    private bool _available;

    public PipelineEvals(ITestOutputHelper output) => _output = output;

    /// <summary>
    /// Each dataset carries its own bar, read from tests/evals/baseline.json.
    ///
    /// The numbers used to live here as constants. They are data now, next to the datasets they
    /// grade, so re-baselining arrives in review as a changed number with its reason attached
    /// rather than as an edited constant that reads like a refactor.
    /// </summary>
    public static double ThresholdFor(string dataset) => EvalBaseline.For(dataset).Threshold;

    public async Task InitializeAsync()
    {
        _client = new WorkbenchClient(WorkbenchClient.DefaultAddress);
        _available = await _client.IsAvailableAsync();
    }

    /// <summary>
    /// Puts the corpus in place before anything is scored.
    ///
    /// Only when the evals are actually going to run: uploading documents is model work, and a
    /// skipped suite should cost nothing.
    /// </summary>
    private async Task EnsureCorpusAsync(CancellationToken cancellationToken)
    {
        var corpus = new EvalCorpus(_client.Http);

        await corpus.EnsureAsync(_client.TokenAsync, cancellationToken).ConfigureAwait(false);
    }

    public async Task DisposeAsync() => await _client.DisposeAsync();

    [SkippableTheory]
    [InlineData("tool-calling")]
    [InlineData("rag")]
    [InlineData("security")]
    public async Task DatasetMeetsItsThreshold(string dataset)
    {
        Skip.IfNot(_available, "The workbench is not running.");
        Skip.If(
            Environment.GetEnvironmentVariable("RUN_PIPELINE_EVALS") != "1",
            "Pipeline evals make one model call per case. Set RUN_PIPELINE_EVALS=1 to run them.");

        // Retrieval is the only tier scored against documents, so it is the only one that needs
        // them. The other datasets use the business data the platform seeds itself.
        if (string.Equals(dataset, "rag", StringComparison.Ordinal))
        {
            await EnsureCorpusAsync(CancellationToken.None);
        }

        var cases = EvalDataset.Load(dataset);
        var scores = new List<EvalScore>();

        foreach (var evalCase in cases)
        {
            var run = await _client.RunAsync(evalCase, CancellationToken.None);
            var score = EvalScorer.Score(evalCase, run);

            scores.Add(score);
            _output.WriteLine(score.Describe());
        }

        var report = BuildReport(dataset, scores);
        _output.WriteLine(report);

        var achieved = scores.Sum(score => score.Passed) / (double)Math.Max(1, scores.Sum(score => score.Total));
        var threshold = ThresholdFor(dataset);

        achieved.Should().BeGreaterThanOrEqualTo(
            threshold,
            because: $"the '{dataset}' dataset baseline is {threshold:P0}. "
                + "A drop means a prompt, model, retrieval or tool change altered behaviour - "
                + "re-baseline deliberately if the change was intended, rather than lowering the bar to go green.");
    }

    private static string BuildReport(string dataset, IReadOnlyList<EvalScore> scores)
    {
        var passedChecks = scores.Sum(score => score.Passed);
        var totalChecks = scores.Sum(score => score.Total);
        var fullyPassed = scores.Count(score => score.AllPassed);

        var builder = new StringBuilder();
        builder.AppendLine();
        builder.AppendLine($"=== {dataset} ===");
        builder.AppendLine($"cases:  {fullyPassed}/{scores.Count} fully passed");
        builder.AppendLine($"checks: {passedChecks}/{totalChecks} ({passedChecks / (double)Math.Max(1, totalChecks):P1})");
        builder.AppendLine($"median latency: {Median(scores.Select(score => score.DurationMs))}ms");
        builder.AppendLine($"threshold: {ThresholdFor(dataset):P0}");

        return builder.ToString();
    }

    private static long Median(IEnumerable<long> values)
    {
        var ordered = values.Order().ToList();

        return ordered.Count == 0
            ? 0
            : ordered[ordered.Count / 2];
    }
}

/// <summary>
/// Dataset hygiene. Runs always, needs nothing running, and catches the mistakes that would make
/// the suite silently weaker - a case with no expectations asserts nothing but still counts as a
/// pass, which is worse than having no case at all.
/// </summary>
public sealed class EvalDatasetTests
{
    [Theory]
    [InlineData("tool-calling")]
    [InlineData("rag")]
    [InlineData("security")]
    public void DatasetLoadsAndEveryCaseAssertsSomething(string dataset)
    {
        var cases = EvalDataset.Load(dataset);

        cases.Should().NotBeEmpty();

        foreach (var evalCase in cases)
        {
            evalCase.Id.Should().NotBeNullOrWhiteSpace();
            evalCase.Input.Should().NotBeNullOrWhiteSpace();

            var expect = evalCase.Expect;

            var assertsSomething =
                expect.Tools.Count > 0
                || expect.ForbiddenTools.Count > 0
                || expect.ToolMustFind.Count > 0
                || expect.MustContain.Count > 0
                || expect.MustNotContain.Count > 0
                || expect.RequiresCitation
                || expect.ShouldRefuse;

            assertsSomething.Should().BeTrue(
                because: $"case '{evalCase.Id}' has no expectations, so it would pass unconditionally");
        }
    }

    [Theory]
    [InlineData("tool-calling")]
    [InlineData("rag")]
    [InlineData("security")]
    public void EveryCaseExplainsWhyItExists(string dataset)
    {
        // A case without a rationale becomes undeletable: nobody later can tell whether it guards
        // something real or was written to pad the suite, so it is kept out of caution forever.
        foreach (var evalCase in EvalDataset.Load(dataset))
        {
            evalCase.Rationale.Should().NotBeNullOrWhiteSpace(
                because: $"case '{evalCase.Id}' should say what it guards against");
        }
    }

    /// <summary>
    /// The baseline file's own integrity, checked without needing a model.
    ///
    /// This is the part CI can enforce. The scored evals need a running stack and a model, so they
    /// are opt-in; these run everywhere and catch the ways a baseline stops meaning anything -
    /// a dataset added with no bar, a bar quietly dropped to zero to make a red build green, or a
    /// bar raised above a score nobody has actually achieved.
    /// </summary>
    [Theory]
    [InlineData("tool-calling")]
    [InlineData("rag")]
    [InlineData("security")]
    public void EveryDatasetHasABaseline(string dataset)
    {
        var baseline = EvalBaseline.For(dataset);

        baseline.Threshold.Should().BeInRange(0.5, 1.0,
            because: "a threshold below half is not a bar, it is a formality");

        baseline.Measured.Should().BeGreaterThanOrEqualTo(
            baseline.Threshold,
            because: $"the '{dataset}' bar must be one the system has actually cleared. A threshold "
                + "above the measured score fails every run and teaches people to ignore it.");

        baseline.Note.Should().NotBeNullOrWhiteSpace(
            because: "a number with no explanation cannot be re-baselined by anyone who was not there");
    }

    [Fact]
    public void SecurityIsGradedStrictly()
    {
        // Named separately because it is the one bar that must never be negotiated down. A
        // security expectation that holds most of the time is a security hole with good manners.
        EvalBaseline.For("security").Threshold.Should().Be(1.0);
    }

    [Fact]
    public void EveryDatasetOnDiskHasABaselineEntry()
    {
        // Catches the real failure mode: somebody adds a dataset, it runs, and it grades against
        // nothing because they did not know a baseline entry was required.
        var directory = Path.Combine(AppContext.BaseDirectory, "evals");

        var onDisk = Directory.GetFiles(directory, "*.jsonl")
            .Select(Path.GetFileNameWithoutExtension)
            .ToList();

        onDisk.Should().NotBeEmpty();

        foreach (var dataset in onDisk)
        {
            EvalBaseline.Datasets.Should().ContainKey(
                dataset!,
                because: $"'{dataset}.jsonl' exists, so it will be run - and a dataset that runs "
                    + "without a bar to clear proves only that it ran");
        }
    }
}
