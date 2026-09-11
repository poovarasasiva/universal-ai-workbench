using FluentAssertions;
using UniversalAIWorkbench.Application.Configuration;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Configuration;

public class ModelRoutingOptionsTests
{
    [Fact]
    public void Resolve_FallsBackToChatModel_WhenRoleIsUnconfigured()
    {
        var routing = new ModelRoutingOptions { Chat = "llama3.2", Fast = null, Reasoning = null };

        routing.Resolve(ModelRole.Fast).Should().Be("llama3.2");
        routing.Resolve(ModelRole.Reasoning).Should().Be("llama3.2");
    }

    [Fact]
    public void Resolve_PrefersRoleSpecificModel_WhenConfigured()
    {
        var routing = new ModelRoutingOptions
        {
            Chat = "llama3.2",
            Fast = "qwen2.5:0.5b",
            Reasoning = "deepseek-r1:8b"
        };

        routing.Resolve(ModelRole.Chat).Should().Be("llama3.2");
        routing.Resolve(ModelRole.Fast).Should().Be("qwen2.5:0.5b");
        routing.Resolve(ModelRole.Reasoning).Should().Be("deepseek-r1:8b");
    }

    [Fact]
    public void Resolve_Vision_Throws_WhenProfileHasNoVisionModel()
    {
        // Capability detection must fail loudly rather than silently downgrade to a text model,
        // which would produce a confidently wrong answer about an image.
        var routing = new ModelRoutingOptions { Chat = "llama3.2", Vision = null };

        var act = () => routing.Resolve(ModelRole.Vision);

        act.Should().Throw<NotSupportedException>();
    }
}
