namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// Base for every persisted entity that belongs to a tenant.
///
/// Tenancy is modelled on the entity rather than left to query discipline, so that a global query
/// filter can enforce isolation in one place. A missing WHERE clause then leaks nothing, because
/// the filter is applied by the data layer rather than remembered by each caller.
/// </summary>
public abstract class TenantEntity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string TenantId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// Optimistic concurrency token. Two agents acting on the same order is a realistic race in an
    /// agentic system, so a lost update must be detected rather than silently accepted.
    /// </summary>
    public uint Version { get; set; }
}

public sealed class Customer : TenantEntity
{
    /// <summary>Business-facing identifier, e.g. "CUST-1001". Stable and safe to show a model.</summary>
    public required string Code { get; set; }

    public required string Name { get; set; }

    public required string Email { get; set; }

    public string? Region { get; set; }

    public CustomerTier Tier { get; set; } = CustomerTier.Standard;

    public bool IsActive { get; set; } = true;

    public List<Order> Orders { get; set; } = [];
}

public enum CustomerTier
{
    Standard = 0,
    Premium = 1,
    Enterprise = 2
}

public sealed class Order : TenantEntity
{
    /// <summary>Business-facing identifier, e.g. "ORD-1001".</summary>
    public required string Code { get; set; }

    public Guid CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public OrderStatus Status { get; set; } = OrderStatus.Pending;

    public decimal TotalAmount { get; set; }

    public required string Currency { get; set; }

    public DateTimeOffset PlacedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ShippedAt { get; set; }

    public DateTimeOffset? DeliveredAt { get; set; }

    /// <summary>Carrier estimate. Null when the order has not shipped, never a fabricated date.</summary>
    public DateTimeOffset? EstimatedDeliveryAt { get; set; }

    public string? TrackingNumber { get; set; }

    public string? Carrier { get; set; }

    public List<OrderLine> Lines { get; set; } = [];
}

public enum OrderStatus
{
    Pending = 0,
    Confirmed = 1,
    Processing = 2,
    Shipped = 3,
    Delivered = 4,
    Cancelled = 5,
    Failed = 6
}

public sealed class OrderLine
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid OrderId { get; set; }

    public required string Sku { get; set; }

    public required string ProductName { get; set; }

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

public sealed class Incident : TenantEntity
{
    /// <summary>Business-facing identifier, e.g. "INC-2001".</summary>
    public required string Code { get; set; }

    public required string Title { get; set; }

    public required string Description { get; set; }

    public IncidentSeverity Severity { get; set; } = IncidentSeverity.Medium;

    public IncidentStatus Status { get; set; } = IncidentStatus.Open;

    /// <summary>Free-form component label, e.g. "auth-service". Used to correlate related failures.</summary>
    public string? Component { get; set; }

    public Guid? CustomerId { get; set; }

    public Customer? Customer { get; set; }

    public DateTimeOffset DetectedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ResolvedAt { get; set; }

    /// <summary>Recorded root cause, if one was established. Null means unknown, not "none".</summary>
    public string? RootCause { get; set; }

    public string? Resolution { get; set; }
}

public enum IncidentSeverity
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3
}

public enum IncidentStatus
{
    Open = 0,
    Investigating = 1,
    Mitigated = 2,
    Resolved = 3,
    Closed = 4
}
