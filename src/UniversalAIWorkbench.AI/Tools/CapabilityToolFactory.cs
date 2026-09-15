using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Tools;

/// <summary>
/// Builds the per-request tool set exposed to the model. This is the boundary between what the
/// model may ask for and what the application will do.
/// </summary>
public sealed class CapabilityToolFactory
{
    private readonly CapabilityRegistry _registry;
    private readonly CapabilityInvoker _invoker;
    private readonly ILogger<CapabilityToolFactory> _logger;

    public CapabilityToolFactory(
        CapabilityRegistry registry,
        CapabilityInvoker invoker,
        ILogger<CapabilityToolFactory> logger)
    {
        _registry = registry;
        _invoker = invoker;
        _logger = logger;
    }

    /// <param name="budget">
    /// Shared tool-call budget for the request. Exhausting it turns further calls into refusals
    /// rather than errors, so an agent that keeps reaching for tools terminates instead of looping.
    /// </param>
    public IList<AITool> CreateTools(
        CallerContext caller,
        CapabilityInvocationContext context,
        ToolCallBudget budget)
    {
        var tools = new List<AITool>();

        foreach (var descriptor in _registry.Descriptors)
        {
            // Capabilities outside the workflow allow-list are not merely refused at call time -
            // they are never described to the model at all, so it cannot plan around a tool it is
            // not permitted to use, and cannot learn that the tool exists.
            if (context.AllowedCapabilities is not null && !context.AllowedCapabilities.Contains(descriptor.Name))
            {
                continue;
            }

            tools.Add(new CapabilityFunction(descriptor, _invoker, caller, context, budget, _logger));
        }

        return tools;
    }
}

/// <summary>
/// Request-scoped tool-call counter. A hard ceiling enforced in deterministic code is what makes
/// an unbounded agent loop impossible, independent of anything the model decides to do.
/// </summary>
public sealed class ToolCallBudget
{
    private int _remaining;

    private readonly List<string> _invoked = [];
    private readonly Lock _invokedGate = new();

    public ToolCallBudget(int maxCalls) => _remaining = maxCalls;

    public int Remaining => Volatile.Read(ref _remaining);

    /// <summary>
    /// Which capabilities actually ran, in order.
    ///
    /// Recorded here because this is the one place a tool call is admitted, so the list cannot
    /// disagree with the count. It exists for evaluation: a tool-selection dataset asks whether the
    /// right tool ran, and a model's own account of what it called is exactly the thing that cannot
    /// be trusted to answer that.
    /// </summary>
    public IReadOnlyList<string> Invoked
    {
        get
        {
            lock (_invokedGate)
            {
                return _invoked.ToList();
            }
        }
    }

    /// <summary>Thread-safe: parallel tool calls within a single turn share one budget.</summary>
    public bool TryConsume(string? capability = null)
    {
        while (true)
        {
            var current = Volatile.Read(ref _remaining);
            if (current <= 0)
            {
                return false;
            }

            if (Interlocked.CompareExchange(ref _remaining, current - 1, current) == current)
            {
                if (capability is not null)
                {
                    lock (_invokedGate)
                    {
                        _invoked.Add(capability);
                    }
                }

                return true;
            }
        }
    }
}
