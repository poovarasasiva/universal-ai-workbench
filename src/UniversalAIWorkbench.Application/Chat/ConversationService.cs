using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Chat;

/// <summary>
/// One exchange in progress: which thread it belongs to, and the history the model will see.
/// </summary>
/// <param name="History">Compacted history, oldest first. Not the whole thread.</param>
/// <param name="Created">True when this request opened the thread.</param>
public sealed record ConversationTurn(
    Guid ConversationId,
    IReadOnlyList<ChatTurn> History,
    bool Created);

/// <summary>
/// Server-side chat threads.
///
/// Before this existed, history was whatever the caller sent. That made the thread a property of
/// one browser tab: it did not survive a refresh, it could not be continued anywhere else, and it
/// grew until the input guardrail refused the request. It also meant the client could rewrite what
/// had been said, since nothing on the server knew any better.
///
/// The client still may send its own history - that path is unchanged for callers who want it -
/// but when a conversation id is supplied the server's record is authoritative and any history in
/// the request is ignored.
/// </summary>
public sealed class ConversationService
{
    private readonly IConversationStore _store;
    private readonly IOptionsMonitor<ConversationOptions> _options;

    public ConversationService(IConversationStore store, IOptionsMonitor<ConversationOptions> options)
    {
        _store = store;
        _options = options;
    }

    public bool Enabled => _options.CurrentValue.Enabled;

    /// <summary>
    /// Resolves the thread for this request and returns the history to replay.
    ///
    /// A missing conversation and one belonging to another user are the same failure on purpose.
    /// Distinguishing them would turn this into a way to test whether a thread id exists.
    /// </summary>
    public async Task<Result<ConversationTurn>> BeginAsync(
        Guid? conversationId,
        string message,
        CallerContext caller,
        CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;

        if (conversationId is null)
        {
            var created = await _store
                .CreateAsync(
                    caller.TenantId,
                    caller.UserId,
                    ConversationCompactor.TitleFrom(message),
                    cancellationToken)
                .ConfigureAwait(false);

            return Result<ConversationTurn>.Success(new ConversationTurn(created.Id, [], Created: true));
        }

        var conversation = await _store
            .GetAsync(conversationId.Value, caller.TenantId, caller.UserId, cancellationToken)
            .ConfigureAwait(false);

        if (conversation is null)
        {
            return Result<ConversationTurn>.Failure(Error.NotFound(
                "conversation.not_found", "That conversation does not exist."));
        }

        var selected = ConversationCompactor.Select(
            conversation.Messages, options.MaxHistoryCharacters, options.MaxTurns);

        var history = selected
            .Select(turn => new ChatTurn(
                turn.Role == ConversationRole.Assistant ? "assistant" : "user",
                turn.Text))
            .ToList();

        return Result<ConversationTurn>.Success(
            new ConversationTurn(conversation.Id, history, Created: false));
    }

    /// <summary>
    /// Records the exchange once the answer exists.
    ///
    /// Both turns are written together, so a thread never contains a question with no answer
    /// because the process stopped between two writes. An answer that never arrived - a failed or
    /// cancelled turn - is not recorded at all: a thread is a record of what was said, and a
    /// question the assistant never answered would be replayed as context on the next turn as
    /// though it had been.
    /// </summary>
    public Task RecordAsync(
        Guid conversationId,
        string message,
        string answer,
        string? modelId,
        CallerContext caller,
        CancellationToken cancellationToken) =>
        _store.AppendAsync(
            conversationId,
            caller.TenantId,
            caller.UserId,
            [
                new NewMessage(ConversationRole.User, message, CorrelationId: caller.CorrelationId),
                new NewMessage(ConversationRole.Assistant, answer, modelId, caller.CorrelationId)
            ],
            cancellationToken);
}
