using System.Text.Json;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>
/// Everything the platform knows about a capability before it runs.
///
/// The model only ever sees <see cref="Name"/>, <see cref="Description"/> and
/// <see cref="InputSchema"/>. Risk, permission and tenancy metadata is for the application, and is
/// never placed in a prompt - describing a security rule to a model invites it to reason about
/// whether the rule applies, which is not a decision the model gets to make.
/// </summary>
public sealed record CapabilityDescriptor
{
    /// <summary>Stable tool name exposed to the model, e.g. "get_order_status".</summary>
    public required string Name { get; init; }

    /// <summary>Model-facing description. Safe to disclose; contains no internal detail.</summary>
    public required string Description { get; init; }

    /// <summary>JSON Schema for the arguments, used both to prompt the model and to validate it.</summary>
    public required JsonElement InputSchema { get; init; }

    public required RiskLevel Risk { get; init; }

    /// <summary>Permission the caller must hold. Checked against the authenticated identity only.</summary>
    public required string RequiredPermission { get; init; }

    /// <summary>Whether this capability is exposed over the MCP server surface.</summary>
    public bool ExposeViaMcp { get; init; }

    /// <summary>Per-call timeout. No capability may run unbounded.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    public bool IsWrite => Risk.IsWrite();

    /// <summary>
    /// Write capabilities must be idempotent-safe to retry, or must carry an idempotency key.
    /// Declared here so the invoker can refuse to retry something that would duplicate an effect.
    /// </summary>
    public bool RequiresIdempotencyKey => Risk >= RiskLevel.HighRiskWrite;
}
