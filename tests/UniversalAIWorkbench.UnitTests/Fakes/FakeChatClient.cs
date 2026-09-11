using Microsoft.Extensions.AI;

namespace UniversalAIWorkbench.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="IChatClient"/> used to exercise application behaviour without a model.
/// Records the messages it received so tests can assert on what was actually sent - notably that
/// the system prompt is application-owned and that caller history cannot displace it.
/// </summary>
internal sealed class FakeChatClient : IChatClient
{
    private readonly Func<IEnumerable<ChatMessage>, ChatResponse> _responder;

    public FakeChatClient(string responseText = "ok")
        : this(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, responseText))
        {
            ModelId = "fake-model",
            Usage = new UsageDetails { InputTokenCount = 11, OutputTokenCount = 7 }
        })
    {
    }

    public FakeChatClient(Func<IEnumerable<ChatMessage>, ChatResponse> responder) => _responder = responder;

    public List<ChatMessage> LastMessages { get; } = [];

    public ChatOptions? LastOptions { get; private set; }

    public int CallCount { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Capture(messages, options);
        return Task.FromResult(_responder(LastMessages));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Capture(messages, options);
        var response = _responder(LastMessages);

        foreach (var word in response.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatResponseUpdate(ChatRole.Assistant, word + " ");
            await Task.Yield();
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    private void Capture(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        CallCount++;
        LastMessages.Clear();
        LastMessages.AddRange(messages);
        LastOptions = options;
    }
}
