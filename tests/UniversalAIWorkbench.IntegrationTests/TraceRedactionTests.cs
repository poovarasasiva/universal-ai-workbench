using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Security;
using UniversalAIWorkbench.Application.Tracing;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Infrastructure.Persistence;
using Xunit;

namespace UniversalAIWorkbench.IntegrationTests;

/// <summary>
/// The trace store is the only place in this platform that keeps payloads at all.
///
/// The audit trail deliberately keeps none, so this is the one store where "we kept the arguments
/// for debugging" could quietly become "we kept a customer's card number for thirty days". These
/// tests go at the real table, because redaction that worked in the detector and not on the way to
/// the database would be exactly as bad as no redaction.
/// </summary>
[Collection(PostgresCollection.Name)]
public class TraceRedactionTests
{
    private const string Tenant = "acme";

    private readonly PostgresFixture _postgres;

    public TraceRedactionTests(PostgresFixture postgres) => _postgres = postgres;

    [Fact]
    public async Task ACardNumberNeverReachesTheTable()
    {
        var correlationId = Guid.NewGuid().ToString("N");

        await WriteAsync(correlationId, input: """{"card":"4111111111111111","order":"ORD-1005"}""");

        // Read from the table directly rather than through the sink, so nothing can be redacted on
        // the way out and give a false pass while the digits sit in the database.
        await using var db = _postgres.CreateContext(new FixedTenantProvider(Tenant));

        var stored = await db.ExecutionTraces
            .IgnoreQueryFilters()
            .Where(entry => entry.CorrelationId == correlationId)
            .Select(entry => entry.Input)
            .FirstAsync();

        stored.Should().NotContain("4111111111111111");
        stored.Should().Contain("[redacted:paymentcard]");

        // And the part that makes the trace worth keeping survives.
        stored.Should().Contain("ORD-1005");
    }

    [Fact]
    public async Task ASecretInAToolResultIsMaskedToo()
    {
        // Output as well as input. A capability that returns a token would otherwise store it,
        // and the output side is easy to forget because it is not what anybody passed in.
        var correlationId = Guid.NewGuid().ToString("N");

        await WriteAsync(
            correlationId,
            input: "{}",
            output: """{"header":"Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9abcdef"}""");

        await using var db = _postgres.CreateContext(new FixedTenantProvider(Tenant));

        var stored = await db.ExecutionTraces
            .IgnoreQueryFilters()
            .Where(entry => entry.CorrelationId == correlationId)
            .Select(entry => entry.Output)
            .FirstAsync();

        stored.Should().NotContain("eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9");
        stored.Should().Contain("[redacted:secret]");
    }

    [Fact]
    public async Task AnOrdinaryArgumentIsStoredUnchanged()
    {
        // The other half, and the one that keeps redaction switched on. A trace that hid what was
        // looked up would explain nothing, and the next person would turn tracing off - at which
        // point the card numbers are not being redacted either, because nothing is stored to
        // redact.
        var correlationId = Guid.NewGuid().ToString("N");
        var arguments = """{"orderCode":"ORD-1005","reason":"the customer changed their mind"}""";

        await WriteAsync(correlationId, input: arguments);

        await using var db = _postgres.CreateContext(new FixedTenantProvider(Tenant));

        var stored = await db.ExecutionTraces
            .IgnoreQueryFilters()
            .Where(entry => entry.CorrelationId == correlationId)
            .Select(entry => entry.Input)
            .FirstAsync();

        stored.Should().Be(arguments);
    }

    private async Task WriteAsync(string correlationId, string input, string? output = null)
    {
        var sink = new ExecutionTraceSink(
            new TraceContextFactory(_postgres, Tenant),
            new TraceOptionsMonitor(new TraceOptions { Enabled = true }),
            new PiiDetector(),
            NullLogger<ExecutionTraceSink>.Instance);

        await sink.WriteAsync(
            new TraceStep
            {
                CorrelationId = correlationId,
                TenantId = Tenant,
                Kind = TraceKind.Capability,
                Name = "cancel_order",
                Input = input,
                Output = output,
                Status = "succeeded",
                DurationMs = 1
            },
            CancellationToken.None);
    }
}

file sealed class TraceContextFactory : IDbContextFactory<WorkbenchDbContext>
{
    private readonly PostgresFixture _postgres;
    private readonly string _tenantId;

    public TraceContextFactory(PostgresFixture postgres, string tenantId)
    {
        _postgres = postgres;
        _tenantId = tenantId;
    }

    public WorkbenchDbContext CreateDbContext() =>
        _postgres.CreateContext(new FixedTenantProvider(_tenantId));
}

file sealed class TraceOptionsMonitor : IOptionsMonitor<TraceOptions>
{
    public TraceOptionsMonitor(TraceOptions value) => CurrentValue = value;

    public TraceOptions CurrentValue { get; }

    public TraceOptions Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<TraceOptions, string?> listener) => null;
}
