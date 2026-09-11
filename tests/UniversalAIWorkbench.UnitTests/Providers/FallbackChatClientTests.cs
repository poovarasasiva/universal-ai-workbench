using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.UnitTests.Fakes;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Providers;

/// <summary>
/// Fallback trades answer quality for availability. These tests pin down where that trade is
/// acceptable and where it is not.
/// </summary>
public class FallbackChatClientTests
{
    [Fact]
    public async Task UsesTheFallback_WhenThePrimaryFails()
    {
        var fallback = new FakeChatClient("answer from the fallback");
        var client = Create(new ThrowingChatClient(new HttpRequestException("connection refused")), fallback);

        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None);

        response.Text.Should().Be("answer from the fallback");
        fallback.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task MarksAFallbackResponseAsDegraded()
    {
        // A downgrade must never be silent. An answer from a weaker model than the caller asked
        // for is a different answer, and a consumer that cannot tell has no way to weigh it.
        var client = Create(new ThrowingChatClient(new HttpRequestException("down")), new FakeChatClient());

        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None);

        response.AdditionalProperties.Should().ContainKey(FallbackChatClient.DegradedKey);
        response.AdditionalProperties![FallbackChatClient.DegradedKey].Should().Be(true);
    }

    [Fact]
    public async Task DoesNotFallBack_ForAHighRiskCall()
    {
        // The decisive case. Degrading the model behind an irreversible action is not a safe
        // default, so a high-risk call fails loudly rather than proceeding on a model the
        // operator did not choose for it.
        var fallback = new FakeChatClient();
        var client = Create(new ThrowingChatClient(new HttpRequestException("down")), fallback);

        var options = new ChatOptions
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [FallbackChatClient.HighRiskKey] = true
            }
        };

        var act = async () => await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "cancel the order")], options, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();
        fallback.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task DoesNotFallBack_WhenTheCallerCancelled()
    {
        // Cancellation means the caller asked to stop. Retrying on another model would do work
        // that nobody wants and that nobody is waiting for.
        var fallback = new FakeChatClient();
        var client = Create(new ThrowingChatClient(new OperationCanceledException()), fallback);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var act = async () => await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hello")], cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        fallback.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task DoesNotTouchTheFallback_WhenThePrimarySucceeds()
    {
        var primary = new FakeChatClient("primary answer");
        var fallback = new FakeChatClient("fallback answer");
        var client = Create(primary, fallback);

        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None);

        response.Text.Should().Be("primary answer");
        fallback.CallCount.Should().Be(0);
        response.AdditionalProperties?.ContainsKey(FallbackChatClient.DegradedKey).Should().NotBe(true);
    }

    private static FallbackChatClient Create(IChatClient primary, IChatClient fallback) =>
        new(primary, fallback, "primary-model", "fallback-model", NullLogger.Instance);
}

/// <summary>Chat client that always throws, for exercising failure paths.</summary>
internal sealed class ThrowingChatClient : IChatClient
{
    private readonly Exception _exception;

    public ThrowingChatClient(Exception exception) => _exception = exception;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) => throw _exception;

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) => throw _exception;

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
