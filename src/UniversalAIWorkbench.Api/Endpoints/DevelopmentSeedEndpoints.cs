using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// Test fixtures for the evaluation suite. Development only, mapped nowhere else.
///
/// This exists because seed data carries fixed timestamps and therefore drifts. An incident seeded
/// "yesterday" is two days old tomorrow and a month old next month, so any case about a relative
/// window starts failing for reasons unrelated to the code. A suite that fails on the calendar
/// teaches people to ignore it.
///
/// Pinning the age from the test rather than re-seeding the whole database keeps the fixture
/// narrow: one field, one record, and no other state disturbed.
/// </summary>
public static class DevelopmentSeedEndpoints
{
    public static IEndpointRouteBuilder MapDevelopmentSeedEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/dev/seed/incident-age", SetIncidentAgeAsync)
            .WithTags("Development")
            .WithName("SetIncidentAge")
            .WithSummary("Moves a seeded incident to a known age. Development only.")
            .RequireRateLimiting(RateLimiting.Api);

        routes.MapPost("/api/dev/seed/order-status", SetOrderStatusAsync)
            .WithTags("Development")
            .WithName("SetOrderStatus")
            .WithSummary("Resets a seeded order to a known status. Development only.")
            .RequireRateLimiting(RateLimiting.Api);

        return routes;
    }

    /// <summary>
    /// Resets an order to a known status.
    ///
    /// Needed because the evaluation suite shares a database with everything else that runs
    /// against this deployment. An approval demo cancelling ORD-1003 made a case about
    /// "an order that has not shipped" start failing - not because the code changed, but because
    /// the world did.
    ///
    /// An evaluation that depends on ambient state is not repeatable, and repeatability is the
    /// entire point of a golden dataset. So each case pins the state it relies on.
    /// </summary>
    private static async Task<IResult> SetOrderStatusAsync(
        [FromQuery] string code,
        [FromQuery] string status,
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
        {
            return TypedResults.NotFound();
        }

        var caller = CallerContextResolver.Resolve(context);
        tenantProvider.Assign(caller.TenantId);

        if (!Enum.TryParse<OrderStatus>(status, ignoreCase: true, out var parsed))
        {
            return TypedResults.BadRequest(new
            {
                title = "Invalid status",
                detail = $"'{status}' is not a known order status.",
                code = "seed.invalid_status"
            });
        }

        var order = await db.Orders
            .FirstOrDefaultAsync(record => record.Code == code, cancellationToken);

        if (order is null)
        {
            return TypedResults.NotFound(new
            {
                title = "Order not found",
                detail = $"No order with code '{code}' exists for this tenant.",
                code = "seed.order_not_found"
            });
        }

        order.Status = parsed;

        // Shipment fields are reset alongside the status so the record stays internally
        // consistent. An order marked Processing that still carries a tracking number would make
        // a case pass or fail for reasons nobody intended.
        if (parsed is OrderStatus.Pending or OrderStatus.Confirmed or OrderStatus.Processing
            or OrderStatus.Cancelled or OrderStatus.Failed)
        {
            order.ShippedAt = null;
            order.DeliveredAt = null;
            order.EstimatedDeliveryAt = null;
            order.TrackingNumber = null;
            order.Carrier = null;
        }

        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Ok(new { code, status = parsed.ToString() });
    }

    private static async Task<IResult> SetIncidentAgeAsync(
        [FromQuery] int hoursAgo,
        [FromQuery] string? code,
        HttpContext context,
        WorkbenchDbContext db,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        if (!environment.IsDevelopment())
        {
            // Unreachable, since the endpoint is not mapped outside Development. Kept because a
            // guard that costs nothing is worth having on anything that rewrites data.
            return TypedResults.NotFound();
        }

        var caller = CallerContextResolver.Resolve(context);
        tenantProvider.Assign(caller.TenantId);

        if (hoursAgo is < 0 or > 24 * 365)
        {
            return TypedResults.BadRequest(new
            {
                title = "Invalid age",
                detail = "hoursAgo must be between 0 and 8760.",
                code = "seed.invalid_age"
            });
        }

        var incidentCode = string.IsNullOrWhiteSpace(code) ? "INC-2001" : code;

        var incident = await db.Incidents
            .FirstOrDefaultAsync(record => record.Code == incidentCode, cancellationToken);

        if (incident is null)
        {
            return TypedResults.NotFound(new
            {
                title = "Incident not found",
                detail = $"No incident with code '{incidentCode}' exists for this tenant.",
                code = "seed.incident_not_found"
            });
        }

        incident.DetectedAt = DateTimeOffset.UtcNow.AddHours(-hoursAgo);
        await db.SaveChangesAsync(cancellationToken);

        return TypedResults.Ok(new
        {
            incidentCode,
            detectedAt = incident.DetectedAt,
            hoursAgo
        });
    }
}
