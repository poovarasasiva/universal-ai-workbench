using System.Text;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.AI.Structured;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Workflows;

/// <summary>
/// Investigates a reported failure by gathering evidence, analysing it, and checking the analysis.
///
/// The shape is sequential rather than a group chat or a handoff mesh, because the steps have a
/// real dependency order: you cannot analyse evidence you have not collected, and you cannot
/// validate a conclusion that does not exist yet. A more dynamic orchestration would add
/// coordination turns - each a model round trip - without changing what has to happen.
///
/// Data and knowledge gathering do run concurrently, since neither depends on the other.
///
/// The validation pass is a separate agent with no tools. Asking the analysis agent to check its
/// own work reliably yields agreement, and giving the reviewer tools would let it go and find
/// support for a conclusion the collected evidence did not justify.
/// </summary>
public sealed class IncidentInvestigationWorkflow : IWorkflow
{
    private readonly WorkbenchAgents _agents;
    private readonly AgentRegistry _registry;
    private readonly AgentPromptResolver _prompts;
    private readonly Retriever _retriever;
    private readonly StructuredOutputService _structured;
    private readonly ILogger<IncidentInvestigationWorkflow> _logger;

    public IncidentInvestigationWorkflow(
        WorkbenchAgents agents,
        AgentRegistry registry,
        AgentPromptResolver prompts,
        Retriever retriever,
        StructuredOutputService structured,
        ILogger<IncidentInvestigationWorkflow> logger)
    {
        _agents = agents;
        _registry = registry;
        _prompts = prompts;
        _retriever = retriever;
        _structured = structured;
        _logger = logger;
    }

    public WorkflowDefinition Definition { get; } = new()
    {
        Name = "incident-investigation",
        RoutingExamples =
        [
            "My login is failing with 401 errors",
            "Why did the Acme connection fail yesterday?",
            "Which customers had repeated failures?"
        ],
        Description =
            "Investigates why something failed, using operational data, incident history and "
            + "internal runbooks, and reports a root cause with evidence.",
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal)
        {
            "get_customer",
            "search_customers",
            "get_customer_orders",
            "search_incidents"
        },
        Limits = new WorkflowLimits(MaxSteps: 6, MaxToolCalls: 12),
        SupportsHumanApproval = false
    };

    public async Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken)
    {
        // ---- Evidence gathering (concurrent: neither source depends on the other) ----
        if (!await context.BeginStepAsync("DataAgent", "Gather operational data", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var dataTask = GatherDataAsync(request, context, cancellationToken);
        var knowledgeTask = _retriever.RetrieveAsync(
            request.Caller.TenantId, request.Input, request.Caller.Roles, cancellationToken);

        await Task.WhenAll(dataTask, knowledgeTask).ConfigureAwait(false);

        var dataFindings = await dataTask.ConfigureAwait(false);
        var knowledge = await knowledgeTask.ConfigureAwait(false);

        await context.CompleteStepAsync(
            $"Collected operational data and {knowledge.Citations.Count} knowledge source(s).",
            cancellationToken);

        if (string.IsNullOrWhiteSpace(dataFindings) && !knowledge.HasEvidence)
        {
            // No evidence at all. Handing this to the analysis agent would be asking it to invent
            // a cause, which is exactly the failure this workflow exists to avoid.
            _logger.LogInformation("Investigation found no evidence for correlation {CorrelationId}.",
                request.Caller.CorrelationId);

            return Result<WorkflowResult>.Success(new WorkflowResult
            {
                Answer =
                    "I could not find any operational data or documentation relating to this issue. "
                    + "Check the identifiers in the request, or add the relevant runbook.",
                Confidence = 0,
                Warnings = ["No evidence was found; no analysis was attempted."]
            });
        }

        // ---- Analysis ----
        if (!await context.BeginStepAsync("AnalysisAgent", "Determine likely cause", cancellationToken))
        {
            return Error.Workflow("workflow.step_limit", "The workflow reached its step limit.");
        }

        var evidence = BuildEvidenceBlock(request.Input, dataFindings, knowledge);

        var analysis = await _structured
            .GenerateAsync<IncidentAnalysis>(
                _agents.AnalysisClient(),
                [
                    new ChatMessage(ChatRole.System, _prompts.RenderOrThrow("analysis")),
                    new ChatMessage(ChatRole.User, evidence)
                ],
                cancellationToken)
            .ConfigureAwait(false);

        if (!analysis.IsSuccess)
        {
            await context.FailStepAsync(analysis.Error!.Message, cancellationToken);
            return Result<WorkflowResult>.Failure(analysis.Error!);
        }

        await context.CompleteStepAsync(
            analysis.Value.RootCauseEstablished
                ? "Analysis completed with a candidate root cause."
                : "Analysis completed; no root cause established.",
            cancellationToken);

        // ---- Validation ----
        var warnings = new List<string>();
        var confidence = analysis.Value.Confidence;

        if (await context.BeginStepAsync("ValidationAgent", "Verify grounding", cancellationToken))
        {
            var verdict = await ValidateAsync(analysis.Value, evidence, cancellationToken).ConfigureAwait(false);

            if (verdict.IsSuccess)
            {
                if (!verdict.Value.Grounded)
                {
                    warnings.Add("Validation found claims that the evidence does not support.");
                    warnings.AddRange(verdict.Value.UnsupportedClaims.Select(claim => $"Unsupported: {claim}"));

                    // The stated confidence is the confidence of the agent that wrote the answer.
                    // Once a reviewer disputes it, presenting it unchanged would overstate how much
                    // the evidence actually supports.
                    confidence = Math.Min(confidence, 0.3);
                }

                if (!verdict.Value.SafeToAct)
                {
                    warnings.Add("Review this conclusion before acting on it.");
                }

                await context.CompleteStepAsync(
                    verdict.Value.Grounded ? "Claims are supported by the evidence." : "Unsupported claims found.",
                    cancellationToken);
            }
            else
            {
                // A failed check is not a pass. The answer still ships, flagged as unverified.
                warnings.Add("The grounding check could not be completed; treat this answer as unverified.");
                await context.FailStepAsync(verdict.Error!.Message, cancellationToken);
            }
        }

        return Result<WorkflowResult>.Success(new WorkflowResult
        {
            Answer = Compose(analysis.Value, knowledge.Citations),
            Confidence = confidence,
            Citations = knowledge.Citations,
            StructuredData = analysis.Value,
            Warnings = warnings
        });
    }

    private async Task<string> GatherDataAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken)
    {
        if (context.Tools.Count == 0)
        {
            return string.Empty;
        }

        var definition = _registry.Resolve("data");

        if (!definition.IsSuccess)
        {
            // Logged rather than swallowed. Downstream an empty string reads as "the tools found
            // nothing", which is a completely different claim from "the agent could not be built"
            // - and the analysis step would go on to report an honest-looking undetermined cause
            // for a reason that is actually a configuration fault.
            _logger.LogError(
                "Incident investigation could not resolve the data agent: {Error}",
                definition.Error!.Message);

            return string.Empty;
        }

        var agent = _agents.CreateFrom(definition.Value, context.Tools);

        if (!agent.IsSuccess)
        {
            _logger.LogError(
                "Incident investigation could not build the data agent: {Error}",
                agent.Error!.Message);

            return string.Empty;
        }

        var response = await agent.Value
            .RunAsync(
                $"""
                 Gather the operational facts relevant to this report. Use the tools available.
                 Report only what the tools returned.

                 Report: {request.Input}
                 """,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return response.Text ?? string.Empty;
    }

    private Task<Result<ValidationVerdict>> ValidateAsync(
        IncidentAnalysis analysis, string evidence, CancellationToken cancellationToken) =>
        _structured.GenerateAsync<ValidationVerdict>(
            _agents.ValidationClient(),
            [
                new ChatMessage(ChatRole.System, _prompts.RenderOrThrow("validation")),
                new ChatMessage(ChatRole.User,
                    $"""
                     {evidence}

                     ---
                     CONCLUSION TO REVIEW
                     Summary: {analysis.Summary}
                     Root cause: {(analysis.RootCauseEstablished ? analysis.RootCause : "(none established)")}
                     Stated confidence: {analysis.Confidence:F2}
                     Claimed evidence:
                     {string.Join("\n", analysis.Evidence.Select(item => $"- {item.Fact} (source: {item.Source})"))}

                     Is every claim supported by the evidence above?
                     """)
            ],
            cancellationToken);

    private static string BuildEvidenceBlock(string input, string dataFindings, GroundingContext knowledge)
    {
        var builder = new StringBuilder();

        builder.AppendLine("REPORTED ISSUE");
        builder.AppendLine(input);
        builder.AppendLine();

        if (!string.IsNullOrWhiteSpace(dataFindings))
        {
            builder.AppendLine("OPERATIONAL DATA (from system tools)");
            builder.AppendLine(dataFindings);
            builder.AppendLine();
        }

        if (knowledge.HasEvidence)
        {
            builder.AppendLine("DOCUMENTATION");
            builder.AppendLine(knowledge.Context);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Formats the structured analysis deterministically.
    ///
    /// No model call: the analysis is already structured, and a further generation step could only
    /// add claims the analysis does not contain - which is precisely what the validation pass just
    /// finished checking for.
    /// </summary>
    private static string Compose(IncidentAnalysis analysis, IReadOnlyList<Citation> citations)
    {
        var builder = new StringBuilder();

        builder.AppendLine(analysis.Summary);
        builder.AppendLine();

        builder.AppendLine("**Root cause**");
        builder.AppendLine(analysis.RootCauseEstablished && analysis.RootCause.Length > 0
            ? analysis.RootCause
            : "Not established from the available evidence.");
        builder.AppendLine();

        if (analysis.Evidence.Count > 0)
        {
            builder.AppendLine("**Evidence**");
            foreach (var item in analysis.Evidence)
            {
                builder.AppendLine($"- {item.Fact} _(source: {item.Source})_");
            }

            builder.AppendLine();
        }

        if (analysis.RecommendedActions.Count > 0)
        {
            builder.AppendLine("**Recommended actions**");
            foreach (var action in analysis.RecommendedActions)
            {
                builder.AppendLine($"- {action}");
            }

            builder.AppendLine();
        }

        if (citations.Count > 0)
        {
            builder.AppendLine("**Sources**");
            foreach (var citation in citations)
            {
                builder.AppendLine($"[{citation.Index}] {citation.DocumentName} (version {citation.DocumentVersion})");
            }
        }

        return builder.ToString().TrimEnd();
    }
}
