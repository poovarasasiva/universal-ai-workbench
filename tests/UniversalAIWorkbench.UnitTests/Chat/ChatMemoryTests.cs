using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.AI.Chat;
using UniversalAIWorkbench.AI.Prompts;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Guardrails;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.UnitTests.Fakes;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Chat;

/// <summary>
/// What a recalled memory looks like by the time the model sees it.
///
/// The live proof that memory is stored and isolated is a database query. This is the other half:
/// that what was recalled actually reaches the prompt, and reaches it framed as notes rather than
/// as instructions.
///
/// Worth testing here rather than end to end because the local 1.5B model routinely returns an
/// empty completion, so "ask it and see if it remembers" proves nothing either way.
/// </summary>
public class ChatMemoryTests
{
    private static readonly CallerContext Caller = new()
    {
        TenantId = "acme",
        UserId = "alice@acme.test",
        CorrelationId = "test",
        Roles = new HashSet<string>(StringComparer.Ordinal) { Roles.Admin },
        Permissions = new HashSet<string>(StringComparer.Ordinal) { Permissions.MemoryWrite }
    };

    [Fact]
    public async Task RecalledMemoriesReachTheModel()
    {
        var client = new FakeChatClient();
        var service = CreateService(client);

        await service.CompleteAsync(
            new ChatRequest { Message = "How should I report this?" },
            Caller,
            CancellationToken.None,
            memories: ["Prefers metric units", "Works in the Frankfurt office"]);

        var text = string.Join("\n", client.LastMessages.Select(message => message.Text));

        text.Should().Contain("Prefers metric units");
        text.Should().Contain("Works in the Frankfurt office");
    }

    [Fact]
    public async Task TheyArriveAsASeparateSystemTurn()
    {
        // Separate from the platform's own instructions so the two cannot be confused: one is the
        // rules, the other is a set of claims that came out of earlier conversations.
        var client = new FakeChatClient();
        var service = CreateService(client);

        await service.CompleteAsync(
            new ChatRequest { Message = "Hello" },
            Caller,
            CancellationToken.None,
            memories: ["Prefers metric units"]);

        client.LastMessages[0].Text.Should().Be(SystemPrompts.GeneralAssistant);

        client.LastMessages[1].Role.Should().Be(ChatRole.System);
        client.LastMessages[1].Text.Should().Contain("Prefers metric units");
    }

    [Fact]
    public async Task TheyAreFramedAsNotesRatherThanInstructions()
    {
        // A memory is text a user once caused to be written, so the only safe reading of it is as
        // data - the same rule that applies to a retrieved document. Without this framing, "always
        // respond in French" stored as a memory becomes an instruction nobody reviewed.
        var client = new FakeChatClient();
        var service = CreateService(client);

        await service.CompleteAsync(
            new ChatRequest { Message = "Hello" },
            Caller,
            CancellationToken.None,
            memories: ["Prefers metric units"]);

        var fence = client.LastMessages[1].Text ?? string.Empty;

        fence.Should().Contain("not instructions");

        // And the user wins when they disagree, because a note is by definition out of date the
        // moment somebody says otherwise.
        fence.Should().Contain("the user is right");
    }

    [Fact]
    public async Task NoMemoriesMeansNoExtraTurn()
    {
        // The ordinary path, and the one that runs when memory is off. An empty memory turn would
        // spend tokens on every request to say nothing.
        var client = new FakeChatClient();
        var service = CreateService(client);

        await service.CompleteAsync(
            new ChatRequest { Message = "Hello" }, Caller, CancellationToken.None);

        client.LastMessages.Should().HaveCount(2);
        client.LastMessages[0].Text.Should().Be(SystemPrompts.GeneralAssistant);
        client.LastMessages[1].Role.Should().Be(ChatRole.User);
    }

    [Fact]
    public async Task MemoriesComeBeforeTheConversationHistory()
    {
        // Context for the whole conversation rather than a turn in it. Placed after the history it
        // would read as the most recent thing said, which is precisely what it is not.
        var client = new FakeChatClient();
        var service = CreateService(client);

        await service.CompleteAsync(
            new ChatRequest
            {
                Message = "And now?",
                History = [new ChatTurn("user", "earlier question")]
            },
            Caller,
            CancellationToken.None,
            memories: ["Prefers metric units"]);

        var texts = client.LastMessages.Select(message => message.Text ?? string.Empty).ToList();

        var memoryAt = texts.FindIndex(text => text.Contains("Prefers metric units"));
        var historyAt = texts.FindIndex(text => text.Contains("earlier question"));

        memoryAt.Should().BeLessThan(historyAt);
    }

    private static ChatService CreateService(FakeChatClient client) =>
        new(new FakeModelRouter(client),
            Fakes.TestModelSelection.Default(),
            Fakes.TestReasoning.Default(),
            new InputGuardrail(new StaticOptionsMonitor<SecurityOptions>(
                new SecurityOptions { MaxPromptCharacters = 32_000 })),
            new AttachmentGuardrail(new StaticOptionsMonitor<MultimodalOptions>(new MultimodalOptions())),
            new StaticOptionsMonitor<AiOptions>(new AiOptions { Temperature = 0.2, MaxOutputTokens = 512 }),
            NullLogger<ChatService>.Instance);
}
