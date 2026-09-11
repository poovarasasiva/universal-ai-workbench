using FluentAssertions;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Workflows;

public class WorkflowRegistryTests
{
    [Fact]
    public void ResolvesARegisteredWorkflowByName()
    {
        var registry = new WorkflowRegistry([new StubWorkflow("order-status")]);

        registry.Resolve("order-status").IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void ReturnsNotFound_ForAnUnknownWorkflow()
    {
        // The intent router can produce a name that does not exist if routing is misconfigured.
        // That must surface as a clean not-found, not as a crash on a null reference.
        var registry = new WorkflowRegistry([new StubWorkflow("order-status")]);

        var result = registry.Resolve("does-not-exist");

        result.IsSuccess.Should().BeFalse();
        result.Error!.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public void RejectsDuplicateWorkflowNamesAtStartup()
    {
        // Failing at construction means a duplicate is a startup crash rather than a coin flip
        // over which implementation handles a request.
        var act = () => new WorkflowRegistry([new StubWorkflow("same"), new StubWorkflow("same")]);

        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void DeclaredCapabilitiesAreExposedForEnforcement()
    {
        var workflow = new StubWorkflow("order-status", "get_order_status", "get_customer");
        var registry = new WorkflowRegistry([workflow]);

        var definition = registry.Definitions.Single();

        definition.RequiredCapabilities.Should().BeEquivalentTo("get_order_status", "get_customer");
    }
}

internal sealed class StubWorkflow : IWorkflow
{
    public StubWorkflow(string name, params string[] capabilities) =>
        Definition = new WorkflowDefinition
        {
            Name = name,
            Description = "Stub workflow.",
            RequiredCapabilities = capabilities.ToHashSet(StringComparer.Ordinal)
        };

    public WorkflowDefinition Definition { get; }

    public Task<Result<WorkflowResult>> ExecuteAsync(
        WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken) =>
        Task.FromResult(Result<WorkflowResult>.Success(new WorkflowResult { Answer = "stub" }));
}
