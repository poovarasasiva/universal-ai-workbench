using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Application.Capabilities.Business;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

public sealed class OrderWriteStore : IOrderWriteStore
{
    private readonly WorkbenchDbContext _db;
    private readonly ILogger<OrderWriteStore> _logger;

    public OrderWriteStore(WorkbenchDbContext db, ILogger<OrderWriteStore> logger)
    {
        _db = db;
        _logger = logger;
    }

    public async Task<Result<string>> CancelOrderAsync(
        string tenantId,
        string orderCode,
        string reason,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        var order = await _db.Orders
            .FirstOrDefaultAsync(
                record => record.TenantId == tenantId && record.Code == orderCode, cancellationToken)
            .ConfigureAwait(false);

        if (order is null)
        {
            return Error.NotFound("order.not_found", $"No order with code '{orderCode}' was found.");
        }

        // Already in the target state: reported as success, not as an error. A retry of a
        // cancellation that already happened has achieved what the caller wanted, and failing it
        // would push a caller toward retrying something that needs no retry.
        if (order.Status == OrderStatus.Cancelled)
        {
            return Result<string>.Success("The order was already cancelled; no change was made.");
        }

        // Business rules live here, not in the prompt. A model can be argued out of a rule; a
        // state check cannot.
        if (order.Status is OrderStatus.Delivered)
        {
            return Error.Conflict(
                "order.already_delivered",
                $"Order '{orderCode}' has already been delivered and cannot be cancelled.");
        }

        if (order.Status is OrderStatus.Shipped)
        {
            return Error.Conflict(
                "order.already_shipped",
                $"Order '{orderCode}' has already shipped. It must be returned rather than cancelled.");
        }

        order.Status = OrderStatus.Cancelled;

        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another actor changed this order between read and write. Two agents acting on one
            // order is a realistic race here, and the correct response is to refuse rather than
            // overwrite a decision made a moment ago.
            _logger.LogWarning("Concurrent modification detected while cancelling order {OrderCode}.", orderCode);

            return Error.Conflict(
                "order.concurrent_modification",
                $"Order '{orderCode}' was modified by someone else. Re-check it and try again.");
        }

        _logger.LogInformation("Order {OrderCode} cancelled. Reason: {Reason}", orderCode, reason);

        return Result<string>.Success($"Order {orderCode} was cancelled.");
    }
}
