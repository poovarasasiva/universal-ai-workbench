using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Application.Capabilities.Business;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Read-side data access for order capabilities.
///
/// These are read models projected in the database, not entities handed out to callers: projecting
/// keeps the column set minimal, avoids loading graphs the answer does not need, and means a later
/// change to an entity cannot silently widen what a tool discloses.
/// </summary>
public sealed class OrderReadStore : IOrderReadStore
{
    private readonly WorkbenchDbContext _db;

    public OrderReadStore(WorkbenchDbContext db) => _db = db;

    public async Task<OrderStatusView?> GetByCodeAsync(
        string tenantId, string orderCode, CancellationToken cancellationToken) =>
        await _db.Orders
            .AsNoTracking()
            // The tenant filter is applied globally by the context; repeating it here is defence in
            // depth for the case where a caller runs in system context.
            .Where(order => order.TenantId == tenantId && order.Code == orderCode)
            .Select(order => new OrderStatusView(
                order.Code,
                order.Customer!.Name,
                order.Status.ToString(),
                order.TotalAmount,
                order.Currency,
                order.PlacedAt,
                order.ShippedAt,
                order.DeliveredAt,
                order.EstimatedDeliveryAt,
                order.Carrier,
                order.TrackingNumber,
                order.Lines
                    .Select(line => new OrderLineView(line.Sku, line.ProductName, line.Quantity, line.UnitPrice))
                    .ToList()))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<OrderStatusView>> FindByCustomerAsync(
        string tenantId, string customerCode, int limit, CancellationToken cancellationToken) =>
        await _db.Orders
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId && order.Customer!.Code == customerCode)
            .OrderByDescending(order => order.PlacedAt)
            .Take(limit)
            .Select(order => new OrderStatusView(
                order.Code,
                order.Customer!.Name,
                order.Status.ToString(),
                order.TotalAmount,
                order.Currency,
                order.PlacedAt,
                order.ShippedAt,
                order.DeliveredAt,
                order.EstimatedDeliveryAt,
                order.Carrier,
                order.TrackingNumber,
                // Line detail is omitted from list results: it multiplies the payload without
                // helping answer a "which orders" question, and tool output is budgeted.
                new List<OrderLineView>()))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Orders matching a fulfilment question, filtered in the database.
    ///
    /// The filtering happens here, in SQL, and that is the entire point. Previously there was no
    /// way to ask for "orders not yet delivered" at all, so the model answered by guessing order
    /// codes and describing whatever came back - which included a delivered order, contradicting
    /// the question it had been asked.
    ///
    /// A tool that returns the wrong rows and trusts the model to drop some of them is not a
    /// filter. It is a suggestion.
    /// </summary>
    public async Task<IReadOnlyList<OrderStatusView>> SearchAsync(
        string tenantId,
        FulfilmentFilter fulfilment,
        string? customerCode,
        int limit,
        CancellationToken cancellationToken)
    {
        var query = _db.Orders
            .AsNoTracking()
            .Where(order => order.TenantId == tenantId);

        query = fulfilment switch
        {
            // Outstanding means somebody is still waiting: placed, not delivered, not written off.
            // Enumerated rather than expressed as "not delivered", so a status added later has to
            // be considered deliberately instead of silently joining the outstanding set.
            FulfilmentFilter.Outstanding => query.Where(order =>
                order.Status == OrderStatus.Pending
                || order.Status == OrderStatus.Confirmed
                || order.Status == OrderStatus.Processing
                || order.Status == OrderStatus.Shipped),

            FulfilmentFilter.Delivered => query.Where(order => order.Status == OrderStatus.Delivered),

            FulfilmentFilter.Cancelled => query.Where(order =>
                order.Status == OrderStatus.Cancelled || order.Status == OrderStatus.Failed),

            _ => query,
        };

        if (!string.IsNullOrWhiteSpace(customerCode))
        {
            query = query.Where(order => order.Customer!.Code == customerCode);
        }

        return await query
            .OrderByDescending(order => order.PlacedAt)
            .Take(limit)
            .Select(order => new OrderStatusView(
                order.Code,
                order.Customer!.Name,
                order.Status.ToString(),
                order.TotalAmount,
                order.Currency,
                order.PlacedAt,
                order.ShippedAt,
                order.DeliveredAt,
                order.EstimatedDeliveryAt,
                order.Carrier,
                order.TrackingNumber,
                new List<OrderLineView>()))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}

public sealed class CustomerReadStore : ICustomerReadStore
{
    private readonly WorkbenchDbContext _db;

    public CustomerReadStore(WorkbenchDbContext db) => _db = db;

    public async Task<CustomerView?> GetByCodeAsync(
        string tenantId, string customerCode, CancellationToken cancellationToken) =>
        await _db.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId && customer.Code == customerCode)
            .Select(customer => new CustomerView(
                customer.Code,
                customer.Name,
                customer.Email,
                customer.Region,
                customer.Tier.ToString(),
                customer.IsActive,
                customer.Orders.Count))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<CustomerView>> SearchAsync(
        string tenantId, string nameFragment, int limit, CancellationToken cancellationToken) =>
        await _db.Customers
            .AsNoTracking()
            .Where(customer => customer.TenantId == tenantId
                // ILike maps to the PostgreSQL case-insensitive operator and is parameterised by
                // Npgsql, so the fragment is never concatenated into SQL.
                && EF.Functions.ILike(customer.Name, $"%{nameFragment}%"))
            .OrderBy(customer => customer.Name)
            .Take(limit)
            .Select(customer => new CustomerView(
                customer.Code,
                customer.Name,
                customer.Email,
                customer.Region,
                customer.Tier.ToString(),
                customer.IsActive,
                customer.Orders.Count))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
}

/// <summary>Database-backed audit sink. Replaces the logging sink once persistence is available.</summary>
public sealed class DatabaseAuditSink : Application.Audit.IAuditSink
{
    private readonly IDbContextFactory<WorkbenchDbContext> _factory;

    public DatabaseAuditSink(IDbContextFactory<WorkbenchDbContext> factory) => _factory = factory;

    public async Task WriteAsync(Application.Audit.AuditEntry entry, CancellationToken cancellationToken)
    {
        // A dedicated short-lived context: an audit record must persist even when the surrounding
        // unit of work is about to be rolled back, which is exactly the case for a denied action.
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        db.AuditRecords.Add(new AuditRecord
        {
            Id = entry.AuditId,
            CorrelationId = entry.CorrelationId,
            TenantId = entry.TenantId,
            UserId = entry.UserId,
            Action = entry.Action,
            Resource = entry.Resource,
            Tool = entry.Tool,
            Risk = entry.Risk,
            Result = entry.Result,
            ReasonCode = entry.ReasonCode,
            TimestampUtc = entry.TimestampUtc
        });

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
