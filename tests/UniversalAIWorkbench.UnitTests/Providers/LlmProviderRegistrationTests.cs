using FluentAssertions;
using Xunit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.AI;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.UnitTests.Providers;

public class LlmProviderRegistrationTests
{
    [Fact]
    public void EveryConfigurableProviderHasExactlyOneImplementation()
    {
        // A value added to AiProvider without a registration would only fail on the first model
        // call. This fails at build time instead.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkbenchAi(new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();

        provider.GetServices<ILlmProvider>().Select(llm => llm.Provider)
            .Should().BeEquivalentTo(Enum.GetValues<AiProvider>());
    }
}
