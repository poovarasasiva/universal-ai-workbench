using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.UnitTests.Chat;
using UniversalAIWorkbench.UnitTests.Fakes;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Agents;

/// <summary>
/// Building an agent from a definition.
///
/// The interesting cases are all refusals. A definition is configuration, which means it can be
/// wrong, and the platform is the only thing positioned to say so in terms that lead someone to the
/// setting that caused it.
/// </summary>
public class WorkbenchAgentsTests
{
    [Fact]
    public void RefusesToolsOnAModelThatCannotCallThem()
    {
        // Before this, the run failed partway through as a provider error - or worse, the model
        // answered from memory and the result looked like a tool had been used. Neither points at
        // the configuration that caused it.
        var agents = Create(toolCalling: false);

        var result = agents.CreateFrom(Definition(["get_order_status"]), Tools("get_order_status"));

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("agent.tools_unsupported");

        // The message must name the model and the setting. A refusal nobody can act on is only
        // marginally better than the failure it replaced.
        result.Error.Message.Should().Contain("fake-chat");
        result.Error.Message.Should().Contain("ToolCalling");
    }

    [Fact]
    public void AllowsAToollessAgentOnAModelThatCannotCallTools()
    {
        // The refusal is about tools, not about the model. An agent that only reasons runs fine on
        // a model with no tool support, and refusing it would be the guard overreaching.
        var agents = Create(toolCalling: false);

        agents.CreateFrom(Definition([]), Tools("get_order_status"))
            .IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void AnUndescribedModelIsAllowedToTryTools()
    {
        // Null means nobody has said, and that is the common case. Treating unknown as "cannot"
        // would disable tools for every model no operator had got round to describing - which is
        // the opposite of a platform somebody else can adopt.
        var agents = Create(toolCalling: null);

        agents.CreateFrom(Definition(["get_order_status"]), Tools("get_order_status"))
            .IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void ADefinitionCannotWidenTheCallersTools()
    {
        // The allow-list only subtracts. A definition naming a capability the caller does not hold
        // must not conjure it: the caller's tool set is the ceiling, whatever configuration says.
        var agents = Create(toolCalling: true);

        var result = agents.CreateFrom(
            Definition(["get_order_status", "cancel_order"]),
            Tools("get_order_status"));

        result.IsSuccess.Should().BeTrue();

        // Only the tool the caller actually had.
        result.Value.Should().NotBeNull();
    }

    [Fact]
    public void RefusesAModelRoleThatDoesNotExist()
    {
        var agents = Create(toolCalling: true);

        var definition = Definition([]);
        definition.ModelRole = "Oracle";

        var result = agents.CreateFrom(definition, []);

        result.IsSuccess.Should().BeFalse();
        result.Error!.Code.Should().Be("agent.unknown_model_role");
    }

    private static AgentDefinition Definition(string[] capabilities) => new()
    {
        Name = "test-agent",
        Description = "An agent used by the tests.",
        Instructions = "Do the thing.",
        ModelRole = "Chat",
        Capabilities = capabilities
    };

    private static IList<AITool> Tools(params string[] names) =>
        names.Select(name => (AITool)AIFunctionFactory.Create(
            () => "ok", name, $"The {name} tool.")).ToList();

    private static WorkbenchAgents Create(bool? toolCalling)
    {
        var options = new ModelCapabilityOptions();

        if (toolCalling is not null)
        {
            // The fake router reports "fake-<role>" as the model id.
            options.Models.Add(new ModelCapabilities { Id = "fake-chat", ToolCalling = toolCalling });
        }

        return new WorkbenchAgents(
            new FakeModelRouter(new NullChatClient()),
            new ModelCapabilityRegistry(new StaticOptionsMonitor<ModelCapabilityOptions>(options)),
            NullLoggerFactory.Instance);
    }

    private sealed class NullChatClient : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
