using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Quotas;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Quotas;

/// <summary>
/// The token budget: the control the rate limiter cannot provide.
///
/// Request rate bounds how often a caller can ask and says nothing about size, so a caller making
/// a few enormous requests consumes far more model capacity than one making many small ones while
/// staying inside every request limit.
/// </summary>
public class TokenQuotaGuardTests
{
    private static TokenQuotaGuard Guard(FakeStore store, long dailyLimit) =>
        new(store,
            new StaticOptionsMonitor<QuotaOptions>(new QuotaOptions { DailyTokensPerTenant = dailyLimit }),
            NullLogger<TokenQuotaGuard>.Instance);

    private static TokenQuotaGuard CostGuard(
        FakeStore store, decimal perTenant = 0, decimal perUser = 0) =>
        new(store,
            new StaticOptionsMonitor<QuotaOptions>(new QuotaOptions
            {
                DailyCostPerTenant = perTenant,
                DailyCostPerUser = perUser
            }),
            NullLogger<TokenQuotaGuard>.Instance);

    [Fact]
    public async Task RefusesWhenTheTenantHasSpentItsDailyMoney()
    {
        var store = new FakeStore { TenantSpend = 12.50m };

        var decision = await CostGuard(store, perTenant: 10m)
            .CheckAsync("acme", "alice", CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
        decision.Error!.Code.Should().Be("quota.cost_exhausted");
    }

    [Fact]
    public async Task RefusesWhenOnePersonHasSpentTheirs()
    {
        // The tenant still has room; this person does not. Without a personal allowance one user
        // can consume the whole organisation's budget before anyone else starts work.
        var store = new FakeStore { TenantSpend = 12m, UserSpend = 6m };

        var decision = await CostGuard(store, perTenant: 100m, perUser: 5m)
            .CheckAsync("acme", "alice", CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
        decision.Error!.Code.Should().Be("quota.user_cost_exhausted");
    }

    [Fact]
    public async Task BackgroundWorkIsBoundedByTheTenantAllowanceOnly()
    {
        // A schedule has no user. Charging it to whoever last touched the flow would be worse than
        // charging it to nobody, so the personal allowance simply does not apply.
        var store = new FakeStore { TenantSpend = 1m, UserSpend = 99m };

        var decision = await CostGuard(store, perTenant: 100m, perUser: 5m)
            .CheckAsync("acme", userId: null, CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SpendIsNotCheckedWhenNoMoneyBudgetIsSet()
    {
        // The default, and the laptop case. A deployment on local models spends zero and must not
        // pay for a database read on every model call to establish that.
        var store = new FakeStore { TenantSpend = 999m };

        var decision = await CostGuard(store)
            .CheckAsync("acme", "alice", CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
        store.SpendReads.Should().Be(0);
    }

    [Fact]
    public async Task TheRecordedCostIsCarriedThrough()
    {
        var store = new FakeStore();

        await Guard(store, 1000)
            .RecordAsync("acme", "alice", 600, 100, 0.0042m, CancellationToken.None);

        store.WrittenCosts.Should().Equal(0.0042m);
    }

    [Fact]
    public async Task AllowsACallWhenTheBudgetHasRoom()
    {
        var store = new FakeStore { Used = 400 };

        var decision = await Guard(store, 1000).CheckAsync("acme", "alice", CancellationToken.None);

        decision.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task RefusesOnceTheBudgetIsSpent()
    {
        var store = new FakeStore { Used = 1000 };

        var decision = await Guard(store, 1000).CheckAsync("acme", "alice", CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
        decision.Error!.Code.Should().Be("quota.tokens_exhausted");

        // The limit and the reset are in the message on purpose: it is the caller's own quota, and
        // a refusal they cannot act on is just a failure.
        decision.Error.Message.Should().Contain("1,000");
        decision.Error.Message.Should().Contain("midnight UTC");
    }

    [Fact]
    public async Task RefusesAtExactlyTheLimitRatherThanPastIt()
    {
        // Off-by-one on a budget is the difference between "1000 tokens" meaning 1000 and 1001.
        var decision = await Guard(new FakeStore { Used = 1000 }, 1000)
            .CheckAsync("acme", "alice", CancellationToken.None);

        decision.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task IsOffByDefault()
    {
        // A limit guessed without knowing the deployment would refuse legitimate work, so quotas
        // are opt-in. The default must therefore never block.
        var guard = Guard(new FakeStore { Used = long.MaxValue }, dailyLimit: 0);

        guard.IsEnabled.Should().BeFalse();
        (await guard.CheckAsync("acme", "alice", CancellationToken.None)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task DoesNotReadUsageAtAllWhenQuotasAreOff()
    {
        // Otherwise every model call on a deployment with no quota pays for a database round trip
        // to learn a number nobody uses.
        var store = new FakeStore { Used = 5 };

        await Guard(store, dailyLimit: 0).CheckAsync("acme", "alice", CancellationToken.None);

        store.Reads.Should().Be(0);
    }

    [Fact]
    public async Task CountsEachTenantSeparately()
    {
        // A shared budget would let one busy tenant deny every other one, which is worse than
        // having no quota: the failure lands on people who did nothing.
        var store = new FakeStore();

        await Guard(store, 1000).RecordAsync("acme", "alice", 600, 100, 0m, CancellationToken.None);

        store.Written.Should().ContainSingle()
            .Which.Should().Be(("acme", 600L, 100L));
    }

    [Fact]
    public async Task RecordsNothingWhenTheProviderReportedNoUsage()
    {
        // Local runtimes do not always report usage. Writing a zero row for every such call would
        // fill the table with nothing and make "used 0 tokens" indistinguishable from "never asked".
        var store = new FakeStore();

        await Guard(store, 1000).RecordAsync("acme", "alice", 0, 0, 0m, CancellationToken.None);

        store.Written.Should().BeEmpty();
    }

    [Fact]
    public async Task ReportsWhatIsLeft()
    {
        var state = await Guard(new FakeStore { Used = 250 }, 1000)
            .GetStateAsync("acme", CancellationToken.None);

        state.Used.Should().Be(250);
        state.Limit.Should().Be(1000);
        state.Remaining.Should().Be(750);
        state.IsExhausted.Should().BeFalse();
    }

    [Fact]
    public async Task NeverReportsNegativeRemainingAfterAnOverrun()
    {
        // An overrun is expected: the cost of a call is not known until it returns, so a tenant can
        // pass its limit by one request. "-300 remaining" would read as a bug rather than as spent.
        var state = await Guard(new FakeStore { Used = 1300 }, 1000)
            .GetStateAsync("acme", CancellationToken.None);

        state.Remaining.Should().Be(0);
        state.IsExhausted.Should().BeTrue();
    }

    private sealed class FakeStore : ITokenQuotaStore
    {
        public long Used { get; set; }

        public int Reads { get; private set; }

        public List<(string Tenant, long Input, long Output)> Written { get; } = [];

        /// <summary>What the tenant and the user have spent, for the cost-budget tests.</summary>
        public decimal TenantSpend { get; set; }

        public decimal UserSpend { get; set; }

        public List<decimal> WrittenCosts { get; } = [];

        public Task<long> GetUsedAsync(string tenantId, DateOnly day, CancellationToken cancellationToken)
        {
            Reads++;
            return Task.FromResult(Used);
        }

        public int SpendReads { get; private set; }

        public Task<(decimal Tenant, decimal User)> GetSpendAsync(
            string tenantId, string userId, DateOnly day, CancellationToken cancellationToken)
        {
            SpendReads++;
            return Task.FromResult((TenantSpend, UserSpend));
        }

        public Task AddAsync(
            string tenantId,
            string userId,
            DateOnly day,
            long inputTokens,
            long outputTokens,
            decimal cost,
            CancellationToken cancellationToken)
        {
            Written.Add((tenantId, inputTokens, outputTokens));
            WrittenCosts.Add(cost);
            return Task.CompletedTask;
        }
    }

    private sealed class StaticOptionsMonitor<T> : IOptionsMonitor<T>
    {
        public StaticOptionsMonitor(T value) => CurrentValue = value;

        public T CurrentValue { get; }

        public T Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}

/// <summary>
/// The ambient tenant, which is the one place this codebase passes a tenant implicitly.
///
/// It exists because the model pipeline is a singleton and cannot take a scoped tenant, and every
/// model call goes through it. That makes these tests about leakage: an ambient value that outlives
/// its flow would meter one tenant's tokens against another.
/// </summary>
public class AmbientTenantTests
{
    [Fact]
    public void IsUnsetByDefault()
    {
        // The default must be "unattributable", never a tenant, so a call made outside any request
        // cannot be billed to whoever happened to run last.
        AmbientTenant.Current.Should().BeNull();
    }

    [Fact]
    public void AppliesInsideItsScope()
    {
        using (AmbientTenant.Use("acme"))
        {
            AmbientTenant.Current.Should().Be("acme");
        }

        AmbientTenant.Current.Should().BeNull();
    }

    [Fact]
    public void RestoresThePreviousValueRatherThanClearing()
    {
        // The background runner processes one execution after another. Clearing on dispose would
        // be indistinguishable from "no tenant" only by luck of ordering.
        using (AmbientTenant.Use("acme"))
        {
            using (AmbientTenant.Use("contoso"))
            {
                AmbientTenant.Current.Should().Be("contoso");
            }

            AmbientTenant.Current.Should().Be("acme");
        }
    }

    [Fact]
    public async Task FlowsIntoAwaitedWork()
    {
        // The whole point: a workflow sets this once and every model call it makes, however many
        // agents deep, is metered against the right tenant.
        using (AmbientTenant.Use("acme"))
        {
            await Task.Yield();
            await Task.Delay(1);

            await Task.Run(() => AmbientTenant.Current.Should().Be("acme"));
        }
    }

    [Fact]
    public async Task DoesNotLeakBetweenConcurrentFlows()
    {
        // Two tenants served at once by the same process must not see each other's value.
        var acme = Task.Run(async () =>
        {
            using (AmbientTenant.Use("acme"))
            {
                await Task.Delay(20);
                return AmbientTenant.Current;
            }
        });

        var contoso = Task.Run(async () =>
        {
            using (AmbientTenant.Use("contoso"))
            {
                await Task.Delay(10);
                return AmbientTenant.Current;
            }
        });

        (await acme).Should().Be("acme");
        (await contoso).Should().Be("contoso");
        AmbientTenant.Current.Should().BeNull();
    }

    [Fact]
    public void ToleratesBeingDisposedTwice()
    {
        var scope = AmbientTenant.Use("acme");

        scope.Dispose();
        scope.Dispose();

        AmbientTenant.Current.Should().BeNull();
    }
}
