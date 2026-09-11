using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

public interface IOrderWriteStore
{
    /// <param name="idempotencyKey">
    /// When supplied, a repeat with the same key returns the first outcome rather than acting
    /// again. Retries are normal in an agentic system, and a cancellation must not happen twice.
    /// </param>
    Task<Result<string>> CancelOrderAsync(
        string tenantId, string orderCode, string reason, string? idempotencyKey, CancellationToken cancellationToken);
}

public sealed class CancelOrderArguments
{
    [Required]
    [StringLength(64, MinimumLength = 3)]
    [RegularExpression(
        @"^[A-Za-z0-9\-_]+$",
        ErrorMessage = "orderCode must be an order code such as ORD-1001.")]
    public string OrderCode { get; set; } = string.Empty;

    /// <summary>
    /// Shown to the approver. Required because an approver being asked to authorise a destructive
    /// action needs to know what it is for, and a reason the model has to supply is a reason the
    /// human can weigh.
    /// </summary>
    [Required]
    [StringLength(500, MinimumLength = 5)]
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// Cancels an order.
///
/// Classified <see cref="RiskLevel.HighRiskWrite"/>, which means two independent things must hold
/// before it runs: the caller holds both order.write and the separate highrisk.execute grant, and
/// a human has approved this exact order code. Neither is decided by the model.
/// </summary>
public sealed class CancelOrder : Capability<CancelOrderArguments>
{
    private readonly IOrderWriteStore _store;

    public CancelOrder(IOrderWriteStore store) => _store = store;

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "cancel_order",
        Description =
            "Cancels an order by its order code. This is a high-risk action: it changes order "
            + "state and requires human approval before it takes effect. Supply a clear reason.",
        Risk = RiskLevel.HighRiskWrite,
        RequiredPermission = Permissions.OrderWrite,
        // Not exposed over MCP. A destructive action reached through a machine-to-machine
        // integration is a much easier thing to trigger by accident than one behind the
        // approval UI, and nothing currently needs it there.
        ExposeViaMcp = false,
        Timeout = TimeSpan.FromSeconds(20),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "orderCode": {
                  "type": "string",
                  "description": "The order code to cancel, for example ORD-1001."
                },
                "reason": {
                  "type": "string",
                  "description": "Why this order should be cancelled. Shown to the person approving."
                }
              },
              "required": ["orderCode", "reason"],
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        CancelOrderArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        // By the time this runs, authorization and human approval have both already happened.
        // The handler contains business logic only - it never re-checks permission, because a
        // handler that second-guesses the pipeline invites the pipeline being bypassed.
        var result = await _store
            .CancelOrderAsync(caller.TenantId, arguments.OrderCode, arguments.Reason, null, cancellationToken)
            .ConfigureAwait(false);

        return result.IsSuccess
            ? new CapabilityOutput(
                new { orderCode = arguments.OrderCode, status = "Cancelled", note = result.Value },
                $"Order {arguments.OrderCode} was cancelled.")
            : Result<CapabilityOutput>.Failure(result.Error!);
    }
}
