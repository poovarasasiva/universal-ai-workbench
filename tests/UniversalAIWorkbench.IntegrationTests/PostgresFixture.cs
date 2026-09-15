using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using UniversalAIWorkbench.Application.Persistence;
using UniversalAIWorkbench.Infrastructure.Persistence;
using Xunit;

namespace UniversalAIWorkbench.IntegrationTests;

/// <summary>
/// A real PostgreSQL, started once for the whole test run.
///
/// These tests exist because the parts of this system that decide who may do what are written in
/// SQL and in database constraints, not only in C#. "Two distinct people must approve" is a unique
/// index; tenant isolation is a global query filter; the audit trail is append-only because of a
/// trigger. A fake or an in-memory provider would answer questions about the C# and stay silent
/// about the half that actually enforces the rule - and would have passed while the constraint was
/// missing.
///
/// Migrations are applied rather than EnsureCreated, so what is tested is the schema a deployment
/// gets, including the triggers and hand-written index definitions that EnsureCreated would skip.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    // Pinned, and matching what docker-compose runs. A test suite that silently follows :latest
    // starts failing on someone else's release schedule.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
        .WithDatabase("workbench")
        .WithUsername("workbench")
        .WithPassword("workbench")
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        await using var db = CreateContext(new FixedTenantProvider("acme"));
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _container.DisposeAsync();

    /// <summary>
    /// A context bound to a tenant, the way a request-scoped one is.
    ///
    /// The tenant is a constructor argument rather than ambient because these tests deliberately
    /// use two of them at once, to check that one tenant cannot see or decide another's rows.
    /// </summary>
    public WorkbenchDbContext CreateContext(ITenantProvider tenantProvider) =>
        new(
            new DbContextOptionsBuilder<WorkbenchDbContext>()
                .UseNpgsql(ConnectionString)
                .Options,
            tenantProvider);
}

/// <summary>A tenant provider fixed at construction, standing in for the request-scoped one.</summary>
public sealed class FixedTenantProvider : ITenantProvider
{
    public FixedTenantProvider(string? tenantId) => TenantId = tenantId;

    public string? TenantId { get; }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
