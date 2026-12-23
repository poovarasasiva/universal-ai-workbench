using FluentAssertions;
using Xunit;
using Microsoft.Extensions.Configuration;
using UniversalAIWorkbench.Api.Setup;

namespace UniversalAIWorkbench.UnitTests.Configuration;

public class ModuleCatalogTests
{
    private static IConfiguration Settings(params (string Key, string Value)[] settings) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(
                settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value))
            .Build();

    [Fact]
    public void AModuleIsOnWhenNothingSaysOtherwise() =>
        ModuleCatalog.Enabled(Settings(), ModuleCatalog.Available())
            .Select(module => module.Name).Should().Contain("hr-policy");

    [Fact]
    public void ConfigurationCanSwitchAModuleOff() =>
        ModuleCatalog.Enabled(
                Settings(("Modules:hr-policy:Enabled", "false")), ModuleCatalog.Available())
            .Should().NotContain(module => module.Name == "hr-policy");
}
