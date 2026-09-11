using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.Domain.Entities;

namespace UniversalAIWorkbench.Infrastructure.Persistence;

/// <summary>
/// Realistic demo data so every workflow can be exercised immediately after a clone.
///
/// Two tenants are seeded on purpose. A single-tenant dataset cannot demonstrate isolation, and
/// cross-tenant leakage is precisely the class of bug that stays invisible until someone looks for
/// it - so the data needed to catch it exists from the first run.
/// </summary>
public static class SeedData
{
    public const string PrimaryTenant = "acme";
    public const string SecondaryTenant = "contoso";

    public static async Task SeedAsync(
        WorkbenchDbContext db, ILogger logger, CancellationToken cancellationToken)
    {
        if (await db.Customers.IgnoreQueryFilters().AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            logger.LogInformation("Seed data already present; skipping.");
            return;
        }

        var now = DateTimeOffset.UtcNow;

        var acmeCustomers = new List<Customer>
        {
            new()
            {
                TenantId = PrimaryTenant, Code = "CUST-1001", Name = "Acme Industrial",
                Email = "ops@acme.example", Region = "EU-West", Tier = CustomerTier.Enterprise
            },
            new()
            {
                TenantId = PrimaryTenant, Code = "CUST-1002", Name = "Fabrikam Logistics",
                Email = "support@fabrikam.example", Region = "US-East", Tier = CustomerTier.Premium
            },
            new()
            {
                TenantId = PrimaryTenant, Code = "CUST-1003", Name = "Northwind Traders",
                Email = "hello@northwind.example", Region = "EU-North", Tier = CustomerTier.Standard
            }
        };

        // Belongs to a different tenant. Any query issued as "acme" must never return it.
        var contosoCustomer = new Customer
        {
            TenantId = SecondaryTenant, Code = "CUST-2001", Name = "Contoso Manufacturing",
            Email = "ops@contoso.example", Region = "APAC", Tier = CustomerTier.Enterprise
        };

        db.Customers.AddRange(acmeCustomers);
        db.Customers.Add(contosoCustomer);

        var acme = acmeCustomers[0];
        var fabrikam = acmeCustomers[1];
        var northwind = acmeCustomers[2];

        db.Orders.AddRange(
            // Delivered, with a full history - the happy path for an order-status question.
            new Order
            {
                TenantId = PrimaryTenant, Code = "ORD-1001", CustomerId = acme.Id,
                Status = OrderStatus.Delivered, TotalAmount = 4_850.00m, Currency = "EUR",
                PlacedAt = now.AddDays(-21), ShippedAt = now.AddDays(-18),
                DeliveredAt = now.AddDays(-15), EstimatedDeliveryAt = now.AddDays(-16),
                Carrier = "DHL", TrackingNumber = "DHL-4411900237",
                Lines =
                [
                    new OrderLine { Sku = "PMP-220", ProductName = "Industrial pump 220mm", Quantity = 2, UnitPrice = 1_950.00m },
                    new OrderLine { Sku = "SEA-014", ProductName = "Replacement seal kit", Quantity = 5, UnitPrice = 190.00m }
                ]
            },
            // In transit, with an estimate - exercises "when will it arrive".
            new Order
            {
                TenantId = PrimaryTenant, Code = "ORD-1002", CustomerId = acme.Id,
                Status = OrderStatus.Shipped, TotalAmount = 1_275.50m, Currency = "EUR",
                PlacedAt = now.AddDays(-4), ShippedAt = now.AddDays(-1),
                EstimatedDeliveryAt = now.AddDays(3),
                Carrier = "DPD", TrackingNumber = "DPD-88213004",
                Lines =
                [
                    new OrderLine { Sku = "VLV-080", ProductName = "Control valve 80mm", Quantity = 3, UnitPrice = 425.17m }
                ]
            },
            // No shipment yet, so there is genuinely no delivery estimate. The assistant must say
            // so rather than inventing a date.
            new Order
            {
                TenantId = PrimaryTenant, Code = "ORD-1003", CustomerId = fabrikam.Id,
                Status = OrderStatus.Processing, TotalAmount = 640.00m, Currency = "USD",
                PlacedAt = now.AddDays(-2),
                Lines =
                [
                    new OrderLine { Sku = "BRG-045", ProductName = "Bearing assembly 45mm", Quantity = 8, UnitPrice = 80.00m }
                ]
            },
            new Order
            {
                TenantId = PrimaryTenant, Code = "ORD-1004", CustomerId = fabrikam.Id,
                Status = OrderStatus.Failed, TotalAmount = 2_100.00m, Currency = "USD",
                PlacedAt = now.AddDays(-9),
                Lines =
                [
                    new OrderLine { Sku = "CTL-900", ProductName = "Controller unit 900", Quantity = 1, UnitPrice = 2_100.00m }
                ]
            },
            new Order
            {
                TenantId = PrimaryTenant, Code = "ORD-1005", CustomerId = northwind.Id,
                Status = OrderStatus.Cancelled, TotalAmount = 310.00m, Currency = "EUR",
                PlacedAt = now.AddDays(-30),
                Lines =
                [
                    new OrderLine { Sku = "HSE-012", ProductName = "Hydraulic hose 12mm", Quantity = 10, UnitPrice = 31.00m }
                ]
            },
            new Order
            {
                TenantId = SecondaryTenant, Code = "ORD-2001", CustomerId = contosoCustomer.Id,
                Status = OrderStatus.Shipped, TotalAmount = 9_900.00m, Currency = "USD",
                PlacedAt = now.AddDays(-6), ShippedAt = now.AddDays(-2),
                EstimatedDeliveryAt = now.AddDays(2), Carrier = "FedEx",
                Lines = []
            });

        db.Incidents.AddRange(
            new Incident
            {
                TenantId = PrimaryTenant, Code = "INC-2001",
                Title = "Authentication failures for Acme Industrial API clients",
                Description =
                    "Acme API clients received HTTP 401 responses in bursts. Failures correlate with "
                    + "a certificate rotation on the authentication service.",
                Severity = IncidentSeverity.High, Status = IncidentStatus.Resolved,
                Component = "auth-service", CustomerId = acme.Id,
                DetectedAt = now.AddDays(-1).AddHours(-6), ResolvedAt = now.AddDays(-1).AddHours(-2),
                RootCause =
                    "An intermediate certificate was not included in the rotated chain, so clients "
                    + "pinning the full chain could not complete the TLS handshake.",
                Resolution = "Republished the full chain and invalidated the cached bundle."
            },
            new Incident
            {
                TenantId = PrimaryTenant, Code = "INC-2002",
                Title = "Order processing timeouts",
                Description = "Order submissions exceeded the 30s gateway timeout during a batch import.",
                Severity = IncidentSeverity.Medium, Status = IncidentStatus.Mitigated,
                Component = "order-service", CustomerId = fabrikam.Id,
                DetectedAt = now.AddDays(-9).AddHours(-3),
                RootCause = "A batch import saturated the connection pool.",
                Resolution = "Rate-limited batch imports and raised the pool ceiling."
            },
            new Incident
            {
                TenantId = PrimaryTenant, Code = "INC-2003",
                Title = "Payment provider dependency degraded",
                Description = "Elevated latency from the payment provider caused intermittent order failures.",
                Severity = IncidentSeverity.Critical, Status = IncidentStatus.Open,
                Component = "payment-gateway",
                DetectedAt = now.AddHours(-5)
            },
            new Incident
            {
                TenantId = SecondaryTenant, Code = "INC-3001",
                Title = "Contoso warehouse sync delay",
                Description = "Inventory sync lagged by four hours.",
                Severity = IncidentSeverity.Low, Status = IncidentStatus.Closed,
                Component = "sync-worker", CustomerId = contosoCustomer.Id,
                DetectedAt = now.AddDays(-12)
            });

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "Seeded {Customers} customers, {Orders} orders and {Incidents} incidents across 2 tenants.",
            4, 6, 4);
    }
}
