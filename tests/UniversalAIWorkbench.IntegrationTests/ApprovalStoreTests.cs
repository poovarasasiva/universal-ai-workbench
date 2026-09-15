using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Approvals;
using UniversalAIWorkbench.Infrastructure.Persistence;
using Xunit;

namespace UniversalAIWorkbench.IntegrationTests;

/// <summary>
/// Approvals, against a real database.
///
/// This class decides whether a high-risk action happens, and a good part of how it decides lives
/// in the schema rather than in the method body: "two distinct people" is a unique index, and two
/// approvals arriving at once would both pass a read-then-write check in C#. Testing it against a
/// fake would have proved the shape of the code and nothing about the rule.
/// </summary>
[Collection(PostgresCollection.Name)]
public class ApprovalStoreTests
{
    private const string Tenant = "acme";

    private readonly PostgresFixture _postgres;

    public ApprovalStoreTests(PostgresFixture postgres) => _postgres = postgres;

    [Fact]
    public async Task OneApprovalIsNotEnoughWhenTwoAreRequired()
    {
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 2);

        var first = await store.DecideAsync(
            approvalId, approve: true, "looks right", Caller("manager-one"), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();

        // Not granted, and the caller is told how many more are needed. Reporting this as approved
        // would tell the first approver of a two-approver refund that the money had moved.
        first.Value.Approved.Should().BeFalse();
        first.Value.Outstanding.Should().Be(1);

        // The decisive check: nothing can find a grant for this action yet.
        var grant = await store.FindGrantAsync(
            runId, "cancel_order", Hash(), CancellationToken.None);

        grant.Should().BeNull("one approval must not authorise an action needing two");
    }

    [Fact]
    public async Task ASecondDistinctApproverCompletesIt()
    {
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 2);

        await store.DecideAsync(approvalId, true, null, Caller("manager-one"), CancellationToken.None);

        var second = await store.DecideAsync(
            approvalId, true, null, Caller("manager-two"), CancellationToken.None);

        second.Value.Approved.Should().BeTrue();
        second.Value.Outstanding.Should().Be(0);

        var grant = await store.FindGrantAsync(runId, "cancel_order", Hash(), CancellationToken.None);

        grant.Should().NotBeNull();
    }

    [Fact]
    public async Task TheSamePersonCannotBeBothApprovers()
    {
        // One person approving twice is one opinion. A second approval that can come from the same
        // account is a formality, not a control.
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 2);

        await store.DecideAsync(approvalId, true, null, Caller("manager-one"), CancellationToken.None);

        var again = await store.DecideAsync(
            approvalId, true, null, Caller("manager-one"), CancellationToken.None);

        again.IsSuccess.Should().BeFalse();
        again.Error!.Code.Should().Be("approval.already_voted");

        var grant = await store.FindGrantAsync(runId, "cancel_order", Hash(), CancellationToken.None);

        grant.Should().BeNull();
    }

    [Fact]
    public async Task TheDatabaseItselfRefusesASecondVoteFromTheSamePerson()
    {
        // The C# check in DecideAsync reads the existing votes and then writes. Two requests that
        // both read before either writes would both pass it, so the rule that actually holds is
        // the unique index - and this test goes at the index directly, with two contexts writing
        // the same row.
        //
        // An earlier version of this test called DecideAsync twice through Task.WhenAll and
        // asserted at most one succeeded. It passed with the unique index removed AND with the C#
        // guard removed, because the two calls never actually overlapped: it was asserting
        // something no mutation could break. Writing the conflicting rows directly is less
        // realistic and far more honest about what is being protected.
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 2);

        var vote = () => new ApprovalVote
        {
            ApprovalId = approvalId,
            TenantId = Tenant,
            DecidedBy = "manager-one",
            Approved = true
        };

        await using var first = _postgres.CreateContext(new FixedTenantProvider(Tenant));
        await using var second = _postgres.CreateContext(new FixedTenantProvider(Tenant));

        first.ApprovalVotes.Add(vote());
        await first.SaveChangesAsync();

        second.ApprovalVotes.Add(vote());

        var conflict = async () => await second.SaveChangesAsync();

        await conflict.Should().ThrowAsync<DbUpdateException>(
            "one person must not be able to satisfy a two-approver rule alone");
    }

    [Fact]
    public async Task ADuplicateVoteIsReportedAsAConflictRatherThanCrashing()
    {
        // The other half: when the constraint does fire, the caller gets an answer they can act
        // on rather than a 500. This is what makes the C# guard's error code the one path callers
        // see, whichever layer actually caught it.
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 2);

        await using (var db = _postgres.CreateContext(new FixedTenantProvider(Tenant)))
        {
            db.ApprovalVotes.Add(new ApprovalVote
            {
                ApprovalId = approvalId,
                TenantId = Tenant,
                DecidedBy = "manager-one",
                Approved = true
            });

            await db.SaveChangesAsync();
        }

        var again = await store.DecideAsync(
            approvalId, true, null, Caller("manager-one"), CancellationToken.None);

        again.IsSuccess.Should().BeFalse();
        again.Error!.Code.Should().Be("approval.already_voted");
    }

    [Fact]
    public async Task OneRejectionEndsItWhateverTheRequiredCount()
    {
        // Needing two people to permit something but two to refuse it would mean a single
        // objection could be outvoted, which inverts what the second approver is for.
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 2);

        var rejected = await store.DecideAsync(
            approvalId, approve: false, "not this one", Caller("manager-one"), CancellationToken.None);

        rejected.IsSuccess.Should().BeTrue();
        rejected.Value.Approved.Should().BeFalse();

        var second = await store.DecideAsync(
            approvalId, true, null, Caller("manager-two"), CancellationToken.None);

        second.IsSuccess.Should().BeFalse();
        second.Error!.Code.Should().Be("approval.already_decided");
    }

    [Fact]
    public async Task AnApproverWithoutTheRequiredRoleIsRefused()
    {
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 1, approverRole: Roles.Support);

        var refused = await store.DecideAsync(
            approvalId, true, null, Caller("manager-one", Roles.Admin), CancellationToken.None);

        refused.IsSuccess.Should().BeFalse();
        refused.Error!.Code.Should().Be("approval.role_required");
    }

    [Fact]
    public async Task ButTheyCanStillRejectIt()
    {
        // Rejecting is the safe direction - nothing happens as a result. A role requirement that
        // blocked rejection would let one stray rule pin a run open until it expired, with nobody,
        // including the requester, able to withdraw it.
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 1, approverRole: Roles.Support);

        var rejected = await store.DecideAsync(
            approvalId, approve: false, "withdrawing", Caller("manager-one", Roles.Admin),
            CancellationToken.None);

        rejected.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task AnApprovalBelongingToAnotherTenantIsNotFound()
    {
        // Not found rather than found-and-refused: confirming the id exists tells a caller
        // something about another tenant's activity.
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 1);

        var other = await store.DecideAsync(
            approvalId, true, null,
            new CallerContext
            {
                TenantId = "globex",
                UserId = "intruder",
                CorrelationId = "test",
                Roles = new HashSet<string>(StringComparer.Ordinal) { Roles.Admin },
                Permissions = new HashSet<string>(StringComparer.Ordinal) { Permissions.HighRiskExecute }
            },
            CancellationToken.None);

        other.IsSuccess.Should().BeFalse();
        other.Error!.Code.Should().Be("approval.not_found");
    }

    [Fact]
    public async Task AGrantIsSingleUse()
    {
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 1);

        await store.DecideAsync(approvalId, true, null, Caller("manager-one"), CancellationToken.None);

        var grant = await store.FindGrantAsync(runId, "cancel_order", Hash(), CancellationToken.None);
        grant.Should().NotBeNull();

        await store.ConsumeAsync(grant!.ApprovalId, CancellationToken.None);

        var again = await store.FindGrantAsync(runId, "cancel_order", Hash(), CancellationToken.None);

        again.Should().BeNull("a consumed approval must not authorise a second execution");
    }

    [Fact]
    public async Task AGrantDoesNotCoverDifferentArguments()
    {
        // The property the whole gate rests on: approving "cancel ORD-1005" must not authorise
        // "cancel ORD-1001".
        var (store, runId) = await SetupAsync();

        var approvalId = await RequestAsync(store, runId, approvalsRequired: 1);

        await store.DecideAsync(approvalId, true, null, Caller("manager-one"), CancellationToken.None);

        var other = await store.FindGrantAsync(
            runId, "cancel_order", ArgumentsHasher.Hash("""{"orderCode":"ORD-1001"}"""),
            CancellationToken.None);

        other.Should().BeNull();
    }

    // ---- helpers -----------------------------------------------------------

    private static string Hash() => ArgumentsHasher.Hash("""{"orderCode":"ORD-1005"}""");

    private static CallerContext Caller(string userId, string role = Roles.Admin) => new()
    {
        TenantId = Tenant,
        UserId = userId,
        CorrelationId = "test",
        Roles = new HashSet<string>(StringComparer.Ordinal) { role },
        Permissions = new HashSet<string>(StringComparer.Ordinal) { Permissions.HighRiskExecute }
    };

    private static Task<Guid> RequestAsync(
        ApprovalStore store,
        Guid runId,
        int approvalsRequired,
        string? approverRole = null) =>
        store.RequestAsync(
            runId,
            Caller("requester"),
            "cancel_order",
            RiskLevel.HighRiskWrite,
            """{"orderCode":"ORD-1005"}""",
            Hash(),
            "The user asked me to.",
            "Cancels an order.",
            approvalsRequired,
            approverRole,
            PolicyTimeoutAction.Reject,
            CancellationToken.None);

    /// <summary>Creates the run an approval hangs off, and a store pointed at this database.</summary>
    private async Task<(ApprovalStore Store, Guid RunId)> SetupAsync()
    {
        var factory = new TestContextFactory(_postgres, Tenant);

        await using var db = factory.CreateDbContext();

        var run = new WorkflowExecution
        {
            TenantId = Tenant,
            WorkflowName = "order-action",
            Input = "Please cancel ORD-1005.",
            RequestedBy = "requester",
            CorrelationId = "test",
            Status = WorkflowStatus.WaitingForApproval
        };

        db.WorkflowExecutions.Add(run);
        await db.SaveChangesAsync();

        var store = new ApprovalStore(
            factory,
            new NoAudit(),
            new StaticOptions<ApprovalOptions>(new ApprovalOptions()),
            NullLogger<ApprovalStore>.Instance);

        return (store, run.Id);
    }
}

/// <summary>Hands out contexts bound to one tenant, as the request-scoped factory does.</summary>
file sealed class TestContextFactory : IDbContextFactory<WorkbenchDbContext>
{
    private readonly PostgresFixture _postgres;
    private readonly string _tenantId;

    public TestContextFactory(PostgresFixture postgres, string tenantId)
    {
        _postgres = postgres;
        _tenantId = tenantId;
    }

    public WorkbenchDbContext CreateDbContext() =>
        _postgres.CreateContext(new FixedTenantProvider(_tenantId));
}

/// <summary>The audit trail has its own tests; these are about the decision.</summary>
file sealed class NoAudit : IAuditSink
{
    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken) =>
        Task.CompletedTask;
}

file sealed class StaticOptions<T> : IOptionsMonitor<T>
{
    public StaticOptions(T value) => CurrentValue = value;

    public T CurrentValue { get; }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
