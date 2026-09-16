namespace UniversalAIWorkbench.Application.Agents;

/// <summary>
/// One agent asking another to do a piece of work.
/// </summary>
/// <param name="ParentRunId">The run this belongs to. Sub-agent work is not a run of its own.</param>
/// <param name="ParentAgent">Who delegated, so a trace reads as a tree rather than a list.</param>
/// <param name="Agent">Who was asked.</param>
/// <param name="Task">What they were asked to do, in the parent's words.</param>
/// <param name="Depth">How deep this is. Zero is the top-level agent.</param>
public sealed record AgentTask(
    Guid ParentRunId,
    string ParentAgent,
    string Agent,
    string Task,
    int Depth,
    string TenantId,
    string CorrelationId);

/// <summary>What a sub-agent produced.</summary>
public sealed record AgentResult(
    string Agent,
    string Answer,
    bool Complete,
    int Steps);

/// <summary>
/// The delegation in progress on this execution path.
///
/// Ambient for the same reason as the token ledger and the clarification collector: the capability
/// that performs a delegation is resolved from a container that knows nothing about which agent is
/// asking, and threading a parent through every capability signature would put a delegation
/// parameter on tools that can never delegate.
///
/// It carries the allow-list rather than looking it up, so the decision about who may be delegated
/// to is made once, from the parent's own definition, at the moment the parent starts.
/// </summary>
/// <param name="Context">
/// The run's context, carried here so the delegation capability can start a sub-agent without a
/// separate accessor. It is the parent's context: steps a sub-agent takes count against the same
/// step and tool limits, which is what makes delegation unable to buy a second allowance.
/// </param>
public sealed record DelegationScope(
    Guid RunId,
    string ParentAgent,
    IReadOnlyList<string> Allowed,
    int Depth,
    string TenantId,
    string CorrelationId,
    Workflows.IWorkflowContext Context)
{
    /// <summary>
    /// How deep delegation may go.
    ///
    /// Two, and the bound is the point rather than the number. Each level multiplies the model
    /// calls a single request can make, and a cycle - A delegates to B delegates to A - would do so
    /// without limit. Depth is the cheapest bound that cannot be argued with: it does not depend on
    /// detecting cycles, on agents being well-behaved, or on anybody noticing.
    /// </summary>
    public const int MaxDepth = 2;

    public bool CanDelegate => Depth < MaxDepth;

    public bool Permits(string agent) =>
        Allowed.Contains(agent, StringComparer.OrdinalIgnoreCase);
}

/// <summary>The delegation scope for the current execution path, if any.</summary>
public static class AmbientDelegation
{
    private static readonly AsyncLocal<DelegationScope?> Value = new();

    public static DelegationScope? Current => Value.Value;

    public static IDisposable Use(DelegationScope? scope) => new Scope(scope);

    private sealed class Scope : IDisposable
    {
        private readonly DelegationScope? _previous;
        private bool _disposed;

        public Scope(DelegationScope? scope)
        {
            _previous = Value.Value;
            Value.Value = scope;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            // Restored rather than cleared: a sub-agent finishing must put the parent's scope back,
            // or the parent's next delegation would look like a top-level one and the depth bound
            // would reset.
            Value.Value = _previous;
            _disposed = true;
        }
    }
}
