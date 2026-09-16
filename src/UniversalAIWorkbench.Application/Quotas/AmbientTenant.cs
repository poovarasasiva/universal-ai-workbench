namespace UniversalAIWorkbench.Application.Quotas;

/// <summary>
/// The tenant whose work the current asynchronous flow is doing.
///
/// An AsyncLocal, which is not how anything else in this codebase passes a tenant - everywhere
/// else it is an explicit <c>CallerContext</c> parameter, and that is the better pattern because
/// it cannot be forgotten and cannot leak between requests by accident.
///
/// This exists because the model pipeline genuinely cannot use it. The chat pipeline is a
/// singleton, built once with its middleware, and every model call in the application passes
/// through it - which is exactly what makes it the right place to enforce a token budget, and
/// exactly what stops it from having a scoped tenant injected. The alternative is threading a
/// tenant through every call site: ChatService, StructuredOutputService, each agent, every
/// workflow. Every one of those is a place to forget, and a forgotten one is unmetered model
/// capacity rather than a compile error.
///
/// It is set in one place per entry point and cleared by the flow ending, which keeps the number
/// of things that can go wrong small:
///
///   - the API, after authentication, from the authenticated claim
///   - the background workflow runner, from the execution's persisted tenant
///
/// A model call made outside both - a startup task, a test - sees null, and the quota middleware
/// treats that as unattributable and lets it through rather than blocking on an unknown tenant.
/// That is recorded in the threat model rather than hidden: an unattributed call is not metered.
/// </summary>
public static class AmbientTenant
{
    private static readonly AsyncLocal<string?> Value = new();

    public static string? Current => Value.Value;

    /// <summary>
    /// Sets the tenant for the current flow and everything it awaits, restoring the previous value
    /// when disposed.
    ///
    /// Restoring rather than clearing matters for the background runner, which processes one
    /// execution after another on the same flow: clearing would be indistinguishable from "no
    /// tenant" only by luck of ordering, and restoring makes nesting behave.
    /// </summary>
    public static IDisposable Use(string? tenantId) => new Scope(tenantId);

    private sealed class Scope : IDisposable
    {
        private readonly string? _previous;
        private bool _disposed;

        public Scope(string? tenantId)
        {
            _previous = Value.Value;
            Value.Value = tenantId;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Value.Value = _previous;
        }
    }
}

/// <summary>
/// The user this execution path belongs to, or null outside a request.
///
/// Beside <see cref="AmbientTenant"/> and set by the same middleware, because the things that need
/// it are the same singletons: the model pipeline meters every call and has no request to ask.
/// Passing a user through every layer between an endpoint and a chat client would put an identity
/// parameter on code whose only involvement is that it happens to sit in between.
///
/// Null is a real answer - a scheduled job has no user - and a null user is counted against the
/// tenant but against nobody's personal allowance. Attributing background work to whichever person
/// last touched the flow would be worse than not attributing it.
/// </summary>
public static class AmbientUser
{
    private static readonly AsyncLocal<string?> Value = new();

    public static string? Current => Value.Value;

    public static IDisposable Use(string? userId) => new Scope(userId);

    private sealed class Scope : IDisposable
    {
        private readonly string? _previous;
        private bool _disposed;

        public Scope(string? userId)
        {
            _previous = Value.Value;
            Value.Value = userId;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            // Restored rather than cleared, for the same reason as the tenant: the background
            // runner processes one execution after another on the same flow.
            Value.Value = _previous;
            _disposed = true;
        }
    }
}
