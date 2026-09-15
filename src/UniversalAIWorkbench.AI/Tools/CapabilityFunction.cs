using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Tools;

/// <summary>
/// Adapts one registered capability into a model-callable <see cref="AIFunction"/>.
///
/// Subclassing <c>AIFunction</c> rather than using <c>AIFunctionFactory.Create</c> is deliberate:
/// the factory derives a schema from a .NET delegate signature, whereas capabilities carry their
/// own declared JSON Schema. Publishing the declared schema guarantees the model is shown exactly
/// the contract the invoker validates against, with no gap between description and enforcement.
///
/// The instance is bound to one caller and one invocation context at construction, so arguments
/// produced by the model can never change whose permissions or whose tenant the call runs under.
/// </summary>
internal sealed class CapabilityFunction : AIFunction
{
    private readonly CapabilityDescriptor _descriptor;
    private readonly CapabilityInvoker _invoker;
    private readonly CallerContext _caller;
    private readonly CapabilityInvocationContext _context;
    private readonly ToolCallBudget _budget;
    private readonly ILogger _logger;

    public CapabilityFunction(
        CapabilityDescriptor descriptor,
        CapabilityInvoker invoker,
        CallerContext caller,
        CapabilityInvocationContext context,
        ToolCallBudget budget,
        ILogger logger)
    {
        _descriptor = descriptor;
        _invoker = invoker;
        _caller = caller;
        _context = context;
        _budget = budget;
        _logger = logger;
    }

    public override string Name => _descriptor.Name;

    public override string Description => _descriptor.Description;

    public override JsonElement JsonSchema => _descriptor.InputSchema;

    public override JsonSerializerOptions JsonSerializerOptions => CapabilityJson.Options;

    protected override async ValueTask<object?> InvokeCoreAsync(
        AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        if (!_budget.TryConsume(_descriptor.Name))
        {
            _logger.LogWarning(
                "Tool-call budget exhausted for correlation {CorrelationId} at capability {Capability}.",
                _caller.CorrelationId, _descriptor.Name);

            return ToolResponse.Refused(
                "The tool-call budget for this request is exhausted. Answer using what you already have.");
        }

        var payload = ToJsonElement(arguments);

        var result = await _invoker
            .InvokeAsync(_descriptor.Name, payload, _caller, _context, cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            // Failures are handed back as ordinary data so the model can adapt. Throwing here would
            // abort an entire workflow over a step that is often recoverable.
            return ToolResponse.Failed(result.Error!.Code, result.Error.Message);
        }

        if (result.Value.RequiresApproval)
        {
            return ToolResponse.PendingApproval(_descriptor.Name);
        }

        return ToolResponse.Succeeded(result.Value.Output!.Data, result.Value.Truncated);
    }

    /// <summary>
    /// Normalises the loosely-typed argument bag into a single JSON document, which is the only
    /// form the invoker accepts. Doing the conversion once here keeps every capability free of
    /// argument-shape handling.
    /// </summary>
    private static JsonElement ToJsonElement(AIFunctionArguments arguments)
    {
        var materialised = arguments.ToDictionary(pair => pair.Key, pair => pair.Value);
        return JsonSerializer.SerializeToElement(materialised, CapabilityJson.Options);
    }
}

/// <summary>
/// Shape of every tool result handed back to the model. A uniform envelope means refusals and
/// failures read as normal, expected outcomes rather than as anomalies to work around.
/// </summary>
internal static class ToolResponse
{
    public static object Succeeded(object? data, bool truncated) =>
        new { status = "ok", truncated, data };

    public static object Failed(string code, string message) =>
        new { status = "error", code, message };

    public static object Refused(string message) =>
        new { status = "refused", message };

    public static object PendingApproval(string capability) =>
        new
        {
            status = "pending_approval",
            message =
                $"'{capability}' requires human approval and has NOT been performed. " +
                "Tell the user that approval is required; do not claim the action is done."
        };
}
