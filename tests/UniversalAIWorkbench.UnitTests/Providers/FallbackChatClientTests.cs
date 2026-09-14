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

    [Fact]
    public async Task FallsBackForAHighRiskCall_OnlyWhenTheOperatorAllowsIt()
    {
        // The default is to fail loudly. An operator who has decided availability matters more
        // than model choice for their deployment can say so, and this is that switch working.
        var fallback = new FakeChatClient("degraded answer");
        var client = new FallbackChatClient(
            new ThrowingChatClient(new HttpRequestException("down")),
            fallback,
            "primary-model",
            "fallback-model",
            NullLogger.Instance,
            allowForHighRisk: true);

        var options = new ChatOptions
        {
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [FallbackChatClient.HighRiskKey] = true
            }
        };

        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "cancel the order")], options, CancellationToken.None);

        response.Text.Should().Be("degraded answer");
        fallback.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task StreamsFromTheFallback_WhenThePrimaryFailsBeforeAnyToken()
    {
        var fallback = new FakeChatClient("answer from the fallback");
        var client = Create(new ThrowingChatClient(new HttpRequestException("down")), fallback);

        var text = await CollectAsync(client);

        text.Should().Contain("answer from the fallback");
        fallback.CallCount.Should().Be(1);
    }

    [Fact]
    public async Task MarksEveryStreamedFallbackUpdateAsDegraded()
    {
        var client = Create(new ThrowingChatClient(new HttpRequestException("down")), new FakeChatClient("one two"));

        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None))
        {
            updates.Add(update);
        }

        updates.Should().NotBeEmpty();
        updates.Should().OnlyContain(u =>
            u.AdditionalProperties != null
            && u.AdditionalProperties.ContainsKey(FallbackChatClient.DegradedKey));
    }

    [Fact]
    public async Task DoesNotFallBack_WhenTheStreamFailsAfterTokensHaveBeenSent()
    {
        // The decisive streaming case. Once the caller has seen part of an answer, restarting on
        // another model would splice two different answers into one stream. Failing is the honest
        // outcome - the reader can see exactly where it stopped.
        var fallback = new FakeChatClient("a completely different answer");
        var client = Create(new FailsMidStreamChatClient(afterUpdates: 2), fallback);

        var received = new List<string>();

        var act = async () =>
        {
            await foreach (var update in client.GetStreamingResponseAsync(
                [new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None))
            {
                received.Add(update.Text);
            }
        };

        await act.Should().ThrowAsync<HttpRequestException>();
        received.Should().HaveCount(2);
        fallback.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task DoesNotTouchTheFallback_WhenTheStreamSucceeds()
    {
        var fallback = new FakeChatClient("fallback answer");
        var client = Create(new FakeChatClient("primary answer"), fallback);

        var text = await CollectAsync(client);

        text.Should().Contain("primary answer");
        fallback.CallCount.Should().Be(0);
    }

    private static async Task<string> CollectAsync(IChatClient client)
    {
        var builder = new System.Text.StringBuilder();

        await foreach (var update in client.GetStreamingResponseAsync(
            [new ChatMessage(ChatRole.User, "hello")], cancellationToken: CancellationToken.None))
        {
            builder.Append(update.Text);
        }

        return builder.ToString();
    }

    private static FallbackChatClient Create(IChatClient primary, IChatClient fallback) =>
        new(primary, fallback, "primary-model", "fallback-model", NullLogger.Instance);
}

/// <summary>Streams a few updates and then fails, for the partial-answer case.</summary>
internal sealed class FailsMidStreamChatClient : IChatClient
{
    private readonly int _afterUpdates;

    public FailsMidStreamChatClient(int afterUpdates) => _afterUpdates = afterUpdates;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new HttpRequestException("down");

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        for (var i = 0; i < _afterUpdates; i++)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, $"part{i} ");
            await Task.Yield();
        }

        throw new HttpRequestException("the stream died halfway");
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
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
