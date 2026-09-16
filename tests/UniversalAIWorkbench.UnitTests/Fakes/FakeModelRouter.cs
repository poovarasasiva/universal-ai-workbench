using Microsoft.Extensions.AI;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.UnitTests.Fakes;

internal sealed class FakeModelRouter : IModelRouter
{
    private readonly IChatClient _client;
    private readonly bool _supportsVision;

    public FakeModelRouter(IChatClient client, bool supportsVision = false)
    {
        _client = client;
        _supportsVision = supportsVision;
    }

    public ModelRole? LastRequestedRole { get; private set; }

    public IChatClient GetClient(ModelRole role = ModelRole.Chat)
    {
        LastRequestedRole = role;
        return _client;
    }

    /// <summary>The model the selection policy asked for, when a test cares which one was chosen.</summary>
    public string? LastRequestedModel { get; private set; }

    public IChatClient GetClientForModel(string modelId)
    {
        LastRequestedModel = modelId;
        return _client;
    }

    public string ResolveModelId(ModelRole role = ModelRole.Chat) => $"fake-{role}".ToLowerInvariant();

    public bool Supports(ModelRole role) => role != ModelRole.Vision || _supportsVision;
}
