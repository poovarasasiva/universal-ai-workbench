using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Providers;

/// <summary>
/// Telling a model how hard to think, and saying so when it cannot.
///
/// The failure worth guarding is silent: a deployment configures high effort for its analysis
/// role, the model ignores it, and the setting looks applied for months because nothing fails.
/// </summary>
public class ModelReasoningPolicyTests
{
    [Fact]
    public void SendsNothingForARoleNobodyConfigured()
    {
        // Null, not None. They are different instructions - null leaves the provider on its own
        // default, None actively tells a reasoning model not to think - and defaulting to None
        // would quietly downgrade every provider whose default is better.
        Policy().For(ModelRole.Chat, "any-model").Should().BeNull();
    }

    [Fact]
    public void AppliesTheConfiguredEffort()
    {
        var policy = Policy(
            roles: new() { ["Reasoning"] = "High" },
            capabilities: new() { ["thinker"] = new ModelCapabilities { Reasoning = true } });

        policy.For(ModelRole.Reasoning, "thinker")!.Effort.Should().Be(ReasoningEffort.High);
    }

    [Fact]
    public void RefusesToApplyAnEffortAModelCannotHonour()
    {
        var log = new CountingLogger();

        var policy = Policy(
            roles: new() { ["Chat"] = "High" },
            capabilities: new() { ["plain"] = new ModelCapabilities { Reasoning = false } },
            logger: log);

        policy.For(ModelRole.Chat, "plain").Should().BeNull();
        log.Warnings.Should().Be(1);
    }

    [Fact]
    public void SaysSoOnceRatherThanOnEveryCall()
    {
        // This sits on the request path. A warning per model call is a log nobody reads and a cost
        // nobody intended.
        var log = new CountingLogger();

        var policy = Policy(
            roles: new() { ["Chat"] = "High" },
            capabilities: new() { ["plain"] = new ModelCapabilities { Reasoning = false } },
            logger: log);

        for (var call = 0; call < 50; call++)
        {
            policy.For(ModelRole.Chat, "plain");
        }

        log.Warnings.Should().Be(1);
    }

    [Fact]
    public void WithholdsTheEffortFromAModelNobodyHasDescribed()
    {
        // The opposite default to every other capability, and this test exists because the first
        // version did the usual thing and broke the platform.
        //
        // Elsewhere unknown means "try it": the cost of guessing wrong is a wasted round trip.
        // Here Ollama returns '"qwen2.5:1.5b" does not support thinking' and fails the request,
        // so guessing wrong on an undescribed model is an outage rather than a degradation.
        var log = new CountingLogger();

        var policy = Policy(roles: new() { ["Chat"] = "Medium" }, logger: log);

        policy.For(ModelRole.Chat, "undescribed").Should().BeNull();
        log.Warnings.Should().Be(1);
    }

    [Fact]
    public void AppliesTheEffortToAModelDescribedAsSupportingIt()
    {
        var policy = Policy(
            roles: new() { ["Chat"] = "Medium" },
            capabilities: new() { ["thinker"] = new ModelCapabilities { Reasoning = true } });

        policy.For(ModelRole.Chat, "thinker")!.Effort.Should().Be(ReasoningEffort.Medium);
    }

    [Fact]
    public void ReportsANonsenseEffortRatherThanGuessing()
    {
        var log = new CountingLogger();

        var policy = Policy(roles: new() { ["Chat"] = "maximum overdrive" }, logger: log);

        policy.For(ModelRole.Chat, "any").Should().BeNull();
        log.Warnings.Should().Be(1);
    }

    private static ModelReasoningPolicy Policy(
        Dictionary<string, string>? roles = null,
        Dictionary<string, ModelCapabilities>? capabilities = null,
        ILogger<ModelReasoningPolicy>? logger = null)
    {
        var options = new ModelReasoningOptions();

        foreach (var (role, effort) in roles ?? [])
        {
            options.Roles[role] = effort;
        }

        var registry = new ModelCapabilityOptions();

        foreach (var (model, described) in capabilities ?? [])
        {
            described.Id = model;
            registry.Models.Add(described);
        }

        return new ModelReasoningPolicy(
            new StaticOptionsMonitor<ModelReasoningOptions>(options),
            new ModelCapabilityRegistry(new StaticOptionsMonitor<ModelCapabilityOptions>(registry)),
            logger ?? new CountingLogger());
    }

    private sealed class CountingLogger : ILogger<ModelReasoningPolicy>
    {
        public int Warnings { get; private set; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings++;
            }
        }
    }
}
