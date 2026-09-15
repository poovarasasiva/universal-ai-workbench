using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Modules;
using UniversalAIWorkbench.Application.Security;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Modules.HrPolicy;

/// <summary>
/// A sample module, and the proof that the module boundary is real.
///
/// It exists to answer one question mechanically: can somebody add a domain this platform has never
/// heard of - its own permission, its own capability, its own agent - without editing core? The
/// answer has to be demonstrable, not asserted, because "extensible" is the easiest claim in
/// software to make and the hardest to keep.
///
/// The honest asterisk: adding a module requires **one** line in the composition root naming it.
/// That is a deliberate choice over assembly scanning, which would make the platform's surface
/// depend on whatever happened to be in the output directory - and the set of things a model can
/// ask for should not be decided by a build artefact.
///
/// It is deliberately small. A module proving the boundary is worth having; a second business
/// domain nobody asked for is the sort of thing that quietly becomes the product.
/// </summary>
public sealed class HrPolicyModule : IWorkbenchModule
{
    public string Name => "hr-policy";

    public string Description => "Looks up internal HR policies by topic.";

    public IReadOnlyCollection<PermissionDescriptor> Permissions =>
    [
        // Its own permission, not a reuse of document.read. Whether somebody may read HR policy is
        // a different decision from whether they may read documents generally, and folding the two
        // together would mean granting one always granted the other.
        new("hr.policy.read", "Read internal HR policies.")
    ];

    public IReadOnlyCollection<AgentDefinition> Agents =>
    [
        new()
        {
            Name = "hr-policy",
            Description = "Answers questions about internal HR policy using the policy lookup.",
            ModelRole = "Chat",
            Version = "v1",

            // Narrowed to this module's own capability. An agent whose job is HR policy has no
            // business reaching orders, whoever is asking - and the allow-list only ever subtracts
            // from what the caller already holds.
            Capabilities = ["lookup_hr_policy"],

            Instructions =
                """
                You answer questions about internal HR policy.

                Rules:
                - Use the policy lookup for every claim about what a policy says.
                - Quote the policy's own wording for anything an employee might act on.
                - If no policy covers the question, say so plainly and do not infer one. An
                  invented HR policy is worse than an unanswered question.
                """
        }
    ];

    public void ConfigureServices(IServiceCollection services) =>
        services.AddScoped<ICapability, LookupHrPolicyCapability>();
}

public sealed class LookupHrPolicyArguments
{
    [Required]
    [Description("The policy topic to look up, for example 'parental leave' or 'expenses'.")]
    [StringLength(120, MinimumLength = 2)]
    public string Topic { get; set; } = string.Empty;
}

/// <summary>
/// Looks up an internal HR policy by topic.
///
/// The data is a fixed table rather than a database, because the point of this capability is the
/// boundary it demonstrates, not the lookup. A real module would take a store through its
/// constructor exactly as a first-party capability does.
///
/// Note what it does NOT do: it does not check permissions, tenancy or approval. Those happened
/// before anything here ran, in the same invoker that governs <c>cancel_order</c>. A module's
/// capability is not trusted more than a core one - it simply does not have to ask.
/// </summary>
public sealed class LookupHrPolicyCapability : Capability<LookupHrPolicyArguments>
{
    private static readonly Dictionary<string, string> Policies = new(StringComparer.OrdinalIgnoreCase)
    {
        ["parental leave"] =
            "Employees with six months' service may take up to 26 weeks of parental leave, "
            + "of which the first 12 are at full pay. Notice of eight weeks is expected where possible.",

        ["expenses"] =
            "Expenses under 100 EUR need a receipt and a line manager's approval. Anything above "
            + "that additionally needs finance approval before the spend, not after.",

        ["remote work"] =
            "Remote work is agreed with a line manager and reviewed every six months. Equipment "
            + "for a home setup is provided by the company and remains company property."
    };

    public override CapabilityDescriptor Descriptor => new()
    {
        Name = "lookup_hr_policy",

        Description =
            "Looks up an internal HR policy by topic, for example 'parental leave', 'expenses' or "
            + "'remote work'. Returns not_found when no policy covers the topic.",

        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "topic": { "type": "string", "description": "The policy topic to look up." }
              },
              "required": ["topic"]
            }
            """),

        Risk = RiskLevel.Read,

        // The module's own permission, declared by the module. Core has never heard of it, and the
        // permission registry would have failed startup if the module had not declared it.
        RequiredPermission = "hr.policy.read",

        // Not exposed to external MCP clients. The default for anything a deployment has not
        // deliberately decided to publish.
        ExposeViaMcp = false
    };

    protected override Task<Result<CapabilityOutput>> HandleAsync(
        LookupHrPolicyArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        if (!Policies.TryGetValue(arguments.Topic.Trim(), out var policy))
        {
            // Reported as a successful lookup with no result, not as an error. "There is no policy
            // on this" is a real answer, and one an agent must be able to repeat rather than treat
            // as a failure worth retrying.
            return Task.FromResult(Result<CapabilityOutput>.Success(new CapabilityOutput(
                new
                {
                    status = "not_found",
                    topic = arguments.Topic,
                    knownTopics = Policies.Keys.Order(StringComparer.Ordinal)
                },
                $"No HR policy covers '{arguments.Topic}'.")));
        }

        return Task.FromResult(Result<CapabilityOutput>.Success(new CapabilityOutput(
            new { status = "ok", topic = arguments.Topic, policy },
            $"Found the HR policy on '{arguments.Topic}'.")));
    }
}
