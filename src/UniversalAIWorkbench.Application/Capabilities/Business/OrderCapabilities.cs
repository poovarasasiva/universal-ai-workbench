using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

/// <summary>
/// Read model returned to the model for an order. Deliberately narrow: it exposes what is needed
/// to answer a status question and nothing else, so an over-broad tool cannot become a data
/// exfiltration path just because it was convenient to write.
/// </summary>
public sealed record OrderStatusView(
    string OrderCode,
    string CustomerName,
    string Status,
    decimal TotalAmount,
    string Currency,
    DateTimeOffset PlacedAt,
    DateTimeOffset? ShippedAt,
    DateTimeOffset? DeliveredAt,
    DateTimeOffset? EstimatedDeliveryAt,
    string? Carrier,
    string? TrackingNumber,
    IReadOnlyList<OrderLineView> Lines);

public sealed record OrderLineView(string Sku, string ProductName, int Quantity, decimal UnitPrice);

/// <summary>
/// Data access for order capabilities. Implemented in Infrastructure; declared here so the
/// capability depends on a contract rather than on EF Core.
/// </summary>
public interface IOrderReadStore
{
    Task<OrderStatusView?> GetByCodeAsync(string tenantId, string orderCode, CancellationToken cancellationToken);

    Task<IReadOnlyList<OrderStatusView>> FindByCustomerAsync(
        string tenantId, string customerCode, int limit, CancellationToken cancellationToken);
}

public sealed class GetOrderStatusArguments
{
    /// <summary>Business order code such as ORD-1001.</summary>
    [Required]
    [StringLength(64, MinimumLength = 3)]
    // Anchored and character-restricted so a malformed or injected value is rejected before it
    // reaches the data layer, rather than relying on the query being parameterised downstream.
    [RegularExpression(@"^[A-Za-z0-9\-_]+$", ErrorMessage = "orderCode may contain only letters, digits, hyphen and underscore.")]
    public string OrderCode { get; set; } = string.Empty;
}

public sealed class GetOrderStatus : Capability<GetOrderStatusArguments>
{
    private readonly IOrderReadStore _store;

    public GetOrderStatus(IOrderReadStore store) => _store = store;

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "get_order_status",
        Description =
            "Gets the current status, shipment and delivery estimate for a single order, by its "
            + "order code (for example ORD-1001). Returns not_found if no such order exists.",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.OrderRead,
        ExposeViaMcp = true,
        Timeout = TimeSpan.FromSeconds(10),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "orderCode": {
                  "type": "string",
                  "description": "The order code, for example ORD-1001."
                }
              },
              "required": ["orderCode"],
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        GetOrderStatusArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        // Scoped by the authenticated tenant, never by anything in the arguments. A model that
        // supplies another tenant order code simply finds nothing.
        var order = await _store
            .GetByCodeAsync(caller.TenantId, arguments.OrderCode, cancellationToken)
            .ConfigureAwait(false);

        if (order is null)
        {
            return Error.NotFound(
                "order.not_found", $"No order with code '{arguments.OrderCode}' was found.");
        }

        return new CapabilityOutput(order, $"Order {order.OrderCode} is {order.Status}.");
    }
}

public sealed class GetCustomerOrdersArguments
{
    [Required]
    [StringLength(64, MinimumLength = 3)]
    [RegularExpression(@"^[A-Za-z0-9\-_]+$")]
    public string CustomerCode { get; set; } = string.Empty;

    /// <summary>Hard-capped server side; a model asking for more is silently clamped, not trusted.</summary>
    [Range(1, 50)]
    public int Limit { get; set; } = 10;
}

public sealed class GetCustomerOrders : Capability<GetCustomerOrdersArguments>
{
    private const int MaxLimit = 50;

    private readonly IOrderReadStore _store;

    public GetCustomerOrders(IOrderReadStore store) => _store = store;

    public override CapabilityDescriptor Descriptor { get; } = new()
    {
        Name = "get_customer_orders",
        Description =
            "Lists recent orders for a customer, by customer code (for example CUST-1001), "
            + "most recent first.",
        Risk = RiskLevel.Read,
        RequiredPermission = Permissions.OrderRead,
        ExposeViaMcp = true,
        Timeout = TimeSpan.FromSeconds(15),
        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "customerCode": {
                  "type": "string",
                  "description": "The customer code, for example CUST-1001."
                },
                "limit": {
                  "type": "integer",
                  "description": "Maximum orders to return (1-50). Defaults to 10.",
                  "minimum": 1,
                  "maximum": 50
                }
              },
              "required": ["customerCode"],
              "additionalProperties": false
            }
            """)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        GetCustomerOrdersArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        var limit = Math.Clamp(arguments.Limit, 1, MaxLimit);

        var orders = await _store
            .FindByCustomerAsync(caller.TenantId, arguments.CustomerCode, limit, cancellationToken)
            .ConfigureAwait(false);

        return new CapabilityOutput(
            orders,
            $"Found {orders.Count} order(s) for customer {arguments.CustomerCode}.");
    }
}
