using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Workflows;

/// <summary>
/// Where a request can be routed.
///
/// This replaced a <c>RequestIntent</c> enum plus a switch in an API endpoint that translated its
/// values into workflow names. That had three faults worth pinning against regression: the set of
/// intents was hard-coded in core, the mapping was a second hard-coded list, and the two could
/// disagree with the workflows that actually existed without anything noticing.
/// </summary>
public class IntentCatalogTests
{
    [Fact]
    public void OnlyWorkflowsThatExistAreRoutingDestinations()
    {
        // The enum could name an intent no workflow served, and the switch could name a workflow
        // that had been renamed. Deriving the list from the registry makes both impossible.
        var catalog = Catalog(
            Definition("order-status", Permissions.OrderRead),
            Definition("knowledge-rag", Permissions.KnowledgeRead));

        catalog.OptionsFor(Caller(Permissions.OrderRead, Permissions.KnowledgeRead))
            .Select(option => option.Workflow)
            .Should().BeEquivalentTo(["order-status", "knowledge-rag"]);
    }

    [Fact]
    public void AWorkflowTheCallerCannotStartIsNotOffered()
    {
        // Filtered before the model chooses, not after. Offering a destination the caller cannot
        // start means the router's best answer is sometimes a permission error about a workflow
        // the user never asked for by name.
        var catalog = Catalog(
            Definition("order-status", Permissions.OrderRead),
            Definition("deep-research", Permissions.ResearchExecute));

        catalog.OptionsFor(Caller(Permissions.OrderRead))
            .Select(option => option.Workflow)
            .Should().BeEquivalentTo(["order-status"]);
    }

    [Fact]
    public void ANonRoutableWorkflowIsNeverOffered()
    {
        // order-action cancels orders. The approval gate would catch a wrong routing, but work that
        // should not have started is not made acceptable by being caught later.
        var catalog = Catalog(
            Definition("order-status", Permissions.OrderRead),
            Definition("order-action", Permissions.OrderRead, routable: false));

        catalog.OptionsFor(Caller(Permissions.OrderRead))
            .Select(option => option.Workflow)
            .Should().BeEquivalentTo(["order-status"]);
    }

    [Fact]
    public void AnInventedWorkflowNameIsNotRoutable()
    {
        // The check that makes routing safe: the router's output is model text, and a workflow name
        // a model made up is not something to act on.
        var catalog = Catalog(Definition("order-status", Permissions.OrderRead));

        catalog.IsRoutable("order-status", Caller(Permissions.OrderRead)).Should().BeTrue();
        catalog.IsRoutable("delete-everything", Caller(Permissions.OrderRead)).Should().BeFalse();
    }

    [Fact]
    public void ARealWorkflowTheCallerCannotStartIsAlsoNotRoutable()
    {
        // Not merely "does this name exist". A model that names a genuine workflow belonging to
        // someone else's permission set must not get it run.
        var catalog = Catalog(
            Definition("order-status", Permissions.OrderRead),
            Definition("deep-research", Permissions.ResearchExecute));

        catalog.IsRoutable("deep-research", Caller(Permissions.OrderRead)).Should().BeFalse();
    }

    [Fact]
    public void ANonRoutableWorkflowIsNotRoutableEvenByName()
    {
        var catalog = Catalog(Definition("order-action", Permissions.OrderRead, routable: false));

        catalog.IsRoutable("order-action", Caller(Permissions.OrderRead)).Should().BeFalse();
    }

    [Fact]
    public void TheDefaultIsGeneralAssistanceWhenTheCallerHasIt()
    {
        // It grants no tools and makes no claim about what the user meant, so it does least harm
        // when the platform does not know.
        var catalog = Catalog(
            Definition("general-assistant", Permissions.WorkflowExecute),
            Definition("order-status", Permissions.OrderRead));

        catalog.DefaultFor(Caller(Permissions.WorkflowExecute, Permissions.OrderRead))
            .Should().Be("general-assistant");
    }

    [Fact]
    public void WithNoRoutableWorkflowAtAllTheDefaultIsNull()
    {
        // Null must be treated as "cannot route", not as "use the first thing you find". A caller
        // with no runnable workflow should be told so, not handed one they cannot start.
        var catalog = Catalog(Definition("deep-research", Permissions.ResearchExecute));

        catalog.DefaultFor(Caller(Permissions.OrderRead)).Should().BeNull();
    }

    [Fact]
    public void ExamplesTravelWithTheWorkflowThatOwnsThem()
    {
        // The point of putting them on the definition: a module contributing a workflow contributes
        // its routing examples too, with no edit to core.
        var catalog = Catalog(
            Definition("order-status", Permissions.OrderRead, examples: ["Where is my package?"]));

        catalog.OptionsFor(Caller(Permissions.OrderRead))
            .Single().Examples.Should().BeEquivalentTo(["Where is my package?"]);
    }

    private static IntentCatalog Catalog(params WorkflowDefinition[] definitions) =>
        new(new WorkflowRegistry(definitions.Select(definition => (IWorkflow)new FakeWorkflow(definition))));

    private static WorkflowDefinition Definition(
        string name,
        string permission,
        bool routable = true,
        string[]? examples = null) => new()
    {
        Name = name,
        Description = $"The {name} workflow.",
        RequiredCapabilities = new HashSet<string>(StringComparer.Ordinal),
        RequiredPermission = permission,
        Routable = routable,
        RoutingExamples = examples ?? []
    };

    private static CallerContext Caller(params string[] permissions) => new()
    {
        TenantId = "acme",
        UserId = "someone@acme.test",
        CorrelationId = Guid.NewGuid().ToString("n"),
        Roles = new HashSet<string>(StringComparer.Ordinal) { Roles.User },
        Permissions = new HashSet<string>(permissions, StringComparer.Ordinal)
    };

    private sealed class FakeWorkflow : IWorkflow
    {
        public FakeWorkflow(WorkflowDefinition definition) => Definition = definition;

        public WorkflowDefinition Definition { get; }

        public Task<Result<WorkflowResult>> ExecuteAsync(
            WorkflowRequest request, IWorkflowContext context, CancellationToken cancellationToken) =>
            Task.FromResult(Result<WorkflowResult>.Success(new WorkflowResult { Answer = "ok" }));
    }
}
