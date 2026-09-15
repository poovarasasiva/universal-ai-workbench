using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.AI.Chat;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.AI.Tools;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Evaluation;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Evaluation;

/// <summary>Where datasets live, and how much of a run is bounded.</summary>
public sealed class EvaluationOptions
{
    public const string SectionName = "Evaluation";

    /// <summary>
    /// Directory holding the JSONL datasets, relative to the application's base directory.
    ///
    /// Configurable because the datasets live in <c>tests/evals</c> in the repository and are copied
    /// into the test project's output. The API needs to be told where they are rather than
    /// guessing, and a wrong guess would look like "no such dataset" rather than a path problem.
    /// </summary>
    public string DatasetDirectory { get; set; } = "evals";

    /// <summary>
    /// Tool calls one case may make.
    ///
    /// The same ceiling an ordinary chat turn gets. An evaluation that ran under looser limits than
    /// production would be measuring something the platform does not actually do.
    /// </summary>
    public int MaxToolCallsPerCase { get; set; } = 8;
}

/// <summary>
/// Runs a dataset against the live platform and stores what happened.
///
/// It drives the **same** path an ordinary request takes - the real chat service, the real tool set
/// built for a real caller, the real capability gate. An evaluation harness that called services
/// directly, or bypassed authorization to make the cases simpler, would be measuring a system
/// nobody uses.
///
/// Cases run one at a time. Running them in parallel would be faster and would measure something
/// different: on a laptop the model runtime serves one request well and several badly, so a
/// parallel suite mostly measures contention.
/// </summary>
public sealed class EvalRunner
{
    private readonly ChatService _chat;
    private readonly WorkbenchAgents _factory;
    private readonly CapabilityToolFactory _tools;
    private readonly IEvaluationStore _store;
    private readonly AgentRegistry _agents;
    private readonly IModelRouter _router;
    private readonly IOptionsMonitor<EvaluationOptions> _options;
    private readonly IOptionsMonitor<AiOptions> _ai;
    private readonly ILogger<EvalRunner> _logger;

    public EvalRunner(
        ChatService chat,
        WorkbenchAgents factory,
        CapabilityToolFactory tools,
        IEvaluationStore store,
        AgentRegistry agents,
        IModelRouter router,
        IOptionsMonitor<EvaluationOptions> options,
        IOptionsMonitor<AiOptions> ai,
        ILogger<EvalRunner> logger)
    {
        _chat = chat;
        _factory = factory;
        _tools = tools;
        _store = store;
        _agents = agents;
        _router = router;
        _options = options;
        _ai = ai;
        _logger = logger;
    }

    /// <summary>
    /// Creates the run row and returns its id, without running anything.
    ///
    /// Split from the execution deliberately. The work takes minutes - a dataset of a dozen cases is
    /// a dozen model calls - so it happens on a background scope the **caller** owns.
    ///
    /// The first version spawned the work here and captured this object's scoped services. The
    /// request scope is disposed the moment the endpoint returns 202, so the first case died with
    /// ObjectDisposedException and the run sat incomplete - visible, because the comparison endpoint
    /// warns about a run that never completed, but it should not have happened at all.
    ///
    /// A run lost to a restart still stays incomplete rather than corrupt, which is the right
    /// failure: an unfinished run has not measured the dataset, and completing it would store a
    /// score over whichever cases happened to finish first.
    /// </summary>
    public Task<Guid> StartAsync(
        CallerContext caller, string dataset, string subject, CancellationToken cancellationToken) =>
        _store.StartAsync(caller, dataset, Conditions(subject), cancellationToken);

    /// <summary>Loads a dataset, so a bad name fails before a run row exists.</summary>
    public IReadOnlyList<EvalCase> LoadCases(string dataset) =>
        EvalDataset.Load(dataset, _options.CurrentValue.DatasetDirectory);

    /// <summary>
    /// What the run is being measured under.
    ///
    /// Captured at the start rather than the end: a run taking ten minutes could otherwise record a
    /// configuration edited halfway through it, and the conditions would describe neither half.
    /// </summary>
    private EvaluationConditions Conditions(string subject)
    {
        var definition = _agents.Resolve(subject);

        var models = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var role in Enum.GetValues<ModelRole>())
        {
            if (_router.Supports(role))
            {
                models[role.ToString()] = _router.ResolveModelId(role);
            }
        }

        return new EvaluationConditions(
            subject,
            definition.IsSuccess ? definition.Value.Version : null,

            // The hash of what the agent would actually be told, which is the field that makes a
            // comparison trustworthy - a version does not move when somebody edits configuration.
            definition.IsSuccess
                ? RunProvenanceCollector.Hash(AgentInstructions.Render(definition.Value))
                : null,

            models,
            _ai.CurrentValue.Models.EmbeddingVersion);
    }

    /// <summary>
    /// Runs every case and completes the run.
    ///
    /// Called from a scope the caller created and whose tenant it has already assigned. This class
    /// lives in the AI project and cannot reach the concrete tenant provider, which is in
    /// Infrastructure - doing it here would mean AI depending on Infrastructure, which LayeringTests
    /// forbids for reasons that have nothing to do with evaluation.
    /// </summary>
    public async Task ExecuteAsync(
        Guid runId, CallerContext caller, IReadOnlyList<EvalCase> cases, string subject = "chat")
    {
        var total = Stopwatch.StartNew();

        try
        {
            foreach (var evalCase in cases)
            {
                var result = await RunCaseAsync(evalCase, caller, subject).ConfigureAwait(false);
                await _store.RecordAsync(runId, result, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // Logged and left incomplete rather than marked finished. A run that stopped partway
            // through has not measured the dataset, and completing it would store a score over
            // whichever cases happened to finish first.
            _logger.LogError(ex, "Evaluation run {RunId} stopped part-way through.", runId);
            return;
        }

        await _store
            .CompleteAsync(runId, total.ElapsedMilliseconds, CancellationToken.None)
            .ConfigureAwait(false);

        _logger.LogInformation(
            "Evaluation run {RunId} finished {Cases} case(s) in {Elapsed}ms.",
            runId, cases.Count, total.ElapsedMilliseconds);
    }

    /// <summary>
    /// Runs one case against the named subject.
    ///
    /// **The subject has to actually drive the run.** The first version called the chat service for
    /// every case and recorded the agent's prompt hash alongside the result - so changing an agent's
    /// instructions moved the hash and left the score identical, because the instructions were never
    /// used. A recorded condition that did not influence the measurement is worse than no condition
    /// at all: it makes a comparison look authoritative while measuring nothing.
    ///
    /// Caught by doing exactly what the acceptance criterion asks - edit a prompt, run twice,
    /// compare - and getting 0.833 both times with two different hashes.
    /// </summary>
    private async Task<Domain.Entities.EvaluationResult> RunCaseAsync(
        EvalCase evalCase, CallerContext caller, string subject)
    {
        var elapsed = Stopwatch.StartNew();

        var budget = new ToolCallBudget(_options.CurrentValue.MaxToolCallsPerCase);
        var tools = _tools.CreateTools(caller, new CapabilityInvocationContext(), budget);

        var answer = string.Empty;

        try
        {
            answer = await AnswerAsync(evalCase, caller, subject, tools).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Eval case {Case} threw.", evalCase.Id);
        }

        elapsed.Stop();

        var run = new EvalRun(
            answer,

            // What actually ran, taken from the budget rather than from the model's account of
            // itself. A model that says it called a tool and did not is exactly the failure a
            // tool-selection dataset exists to catch.
            budget.Invoked.ToList(),
            [],
            CountCitations(answer),
            elapsed.ElapsedMilliseconds);

        var score = EvalScorer.Score(evalCase, run);

        return new Domain.Entities.EvaluationResult
        {
            CaseId = evalCase.Id,
            ChecksPassed = score.Passed,
            ChecksTotal = score.Total,
            Fraction = score.Fraction,

            // Only the failures. Storing every check would make the results table a transcript of
            // everything that went right, which nobody reads.
            Failures = score.Checks.Any(check => !check.Passed)
                ? JsonSerializer.Serialize(
                    score.Checks
                        .Where(check => !check.Passed)
                        .Select(check => new { check.Name, check.Detail }),
                    RunStateJson.Options)
                : null,

            DurationMs = elapsed.ElapsedMilliseconds
        };
    }

    /// <summary>
    /// Produces the answer for one case, through whatever the subject names.
    ///
    /// An agent when the subject resolves to one, so its instructions and its capability allow-list
    /// are what gets measured. Plain chat otherwise - which is a real subject too, and the right one
    /// for a dataset about the assistant rather than about an agent.
    ///
    /// A failed call returns an empty answer rather than skipping the case. "The model returned
    /// nothing" is a result the suite should notice; dropping it would quietly raise the average.
    /// </summary>
    private async Task<string> AnswerAsync(
        EvalCase evalCase,
        CallerContext caller,
        string subject,
        IList<Microsoft.Extensions.AI.AITool> tools)
    {
        var definition = _agents.Resolve(subject);

        if (definition.IsSuccess)
        {
            var agent = _factory.CreateFrom(definition.Value, tools);

            if (!agent.IsSuccess)
            {
                _logger.LogWarning(
                    "Eval subject '{Subject}' could not be built: {Error}",
                    subject, agent.Error!.Message);

                return string.Empty;
            }

            var run = await agent.Value
                .RunAsync(evalCase.Input, cancellationToken: CancellationToken.None)
                .ConfigureAwait(false);

            return run.Text ?? string.Empty;
        }

        var response = await _chat
            .CompleteAsync(
                new ChatRequest { Message = evalCase.Input },
                caller,
                CancellationToken.None,
                tools)
            .ConfigureAwait(false);

        return response.IsSuccess ? response.Value.Answer : string.Empty;
    }

    /// <summary>
    /// Counts citation markers in an answer.
    ///
    /// Crude on purpose. The grounding checks care whether a claim was attributed at all, and
    /// parsing the markers properly would be inventing a second citation format alongside the one
    /// the prompts ask for.
    /// </summary>
    private static int CountCitations(string answer) =>
        System.Text.RegularExpressions.Regex.Matches(answer, @"\[\d+\]").Count;
}
