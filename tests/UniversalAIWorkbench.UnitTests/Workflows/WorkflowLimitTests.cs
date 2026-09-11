using FluentAssertions;
using UniversalAIWorkbench.AI.Tools;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Workflows;

public class ToolCallBudgetTests
{
    [Fact]
    public void AllowsExactlyTheBudgetedNumberOfCalls()
    {
        var budget = new ToolCallBudget(3);

        budget.TryConsume().Should().BeTrue();
        budget.TryConsume().Should().BeTrue();
        budget.TryConsume().Should().BeTrue();

        // The fourth is refused, which is what makes an agent tool loop terminate rather than
        // run until something else stops it.
        budget.TryConsume().Should().BeFalse();
        budget.Remaining.Should().Be(0);
    }

    [Fact]
    public void ZeroBudget_RefusesImmediately()
    {
        // A workflow declaring no tools must not be able to make one anyway.
        new ToolCallBudget(0).TryConsume().Should().BeFalse();
    }

    [Fact]
    public async Task NeverExceedsTheBudgetUnderConcurrentCalls()
    {
        // Parallel tool calls within one agent turn share a budget. A non-atomic counter here
        // would let concurrency quietly buy extra calls beyond the configured ceiling.
        const int budgetSize = 50;
        var budget = new ToolCallBudget(budgetSize);

        var granted = 0;

        await Parallel.ForEachAsync(
            Enumerable.Range(0, 500),
            new ParallelOptions { MaxDegreeOfParallelism = 16 },
            (_, _) =>
            {
                if (budget.TryConsume())
                {
                    Interlocked.Increment(ref granted);
                }

                return ValueTask.CompletedTask;
            });

        granted.Should().Be(budgetSize);
        budget.Remaining.Should().Be(0);
    }
}
