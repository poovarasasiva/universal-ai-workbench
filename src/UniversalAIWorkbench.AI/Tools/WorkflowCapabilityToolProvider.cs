using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.AI.Tools;

/// <summary>
/// Supplies a workflow run with its tool set.
///
/// This is where the workflow declaration becomes an enforced boundary: the allow-list the
/// workflow declared is the allow-list the tools are built from, so a workflow physically cannot
/// reach a capability it did not declare - the tool is never created, never described to the
/// model, and would be refused by the invoker even if it were somehow named.
/// </summary>
public sealed class WorkflowCapabilityToolProvider : CapabilityToolProvider
{
    private readonly CapabilityToolFactory _factory;

    public WorkflowCapabilityToolProvider(CapabilityToolFactory factory) => _factory = factory;

    public override WorkflowToolSet CreateFor(
        CallerContext caller, WorkflowDefinition definition, Guid executionId, int maxToolCalls)
    {
        var budget = new ToolCallBudget(maxToolCalls);

        var context = new CapabilityInvocationContext(
            WorkflowId: executionId.ToString(),
            AllowedCapabilities: definition.RequiredCapabilities);

        var tools = _factory.CreateTools(caller, context, budget);

        return new WorkflowToolSet(tools, () => budget.Remaining);
    }
}
