using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

/// <summary>
/// Chat threads belonging to the signed-in user.
///
/// Rate-limited as ordinary API traffic rather than as AI work: listing threads is an indexed
/// read, and metering it against the model concurrency budget would make browsing your own history
/// queue behind whatever the model is doing. That mistake has been made once already in this
/// codebase, on the documents routes, and it surfaced as a 429 nobody could explain.
/// </summary>
public static class ConversationEndpoints
{
    public static IEndpointRouteBuilder MapConversationEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/conversations")
            .WithTags("Conversations")
            .RequireRateLimiting(RateLimiting.Api);

        group.MapGet("/", ListAsync)
            .WithName("ListConversations")
            .WithSummary("Chat threads belonging to the signed-in user, most recent first.");

        group.MapGet("/{id:guid}", GetAsync)
            .WithName("GetConversation")
            .WithSummary("One thread with its full history.");

        group.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("DeleteConversation")
            .WithSummary("Permanently deletes a thread and its messages.");

        return routes;
    }

    private static async Task<IResult> ListAsync(
        HttpContext context,
        IConversationStore store,
        TenantProvider tenantProvider,
        IOptionsMonitor<ConversationOptions> options,
        IHostEnvironment environment,
        CancellationToken cancellationToken,
        int? take = null)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var pageSize = Math.Clamp(take ?? options.CurrentValue.ListPageSize, 1, options.CurrentValue.ListPageSize);

        var conversations = await store
            .ListAsync(caller.TenantId, caller.UserId, pageSize, cancellationToken)
            .ConfigureAwait(false);

        return TypedResults.Ok(new { conversations });
    }

    private static async Task<IResult> GetAsync(
        Guid id,
        HttpContext context,
        IConversationStore store,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var conversation = await store
            .GetAsync(id, caller.TenantId, caller.UserId, cancellationToken)
            .ConfigureAwait(false);

        // Another user's thread and a thread that never existed give the same answer. Telling them
        // apart would turn this route into a way to test which ids are real.
        if (conversation is null)
        {
            return Error.NotFound("conversation.not_found", "That conversation does not exist.")
                .ToProblem(context);
        }

        return TypedResults.Ok(new
        {
            id = conversation.Id,
            title = conversation.Title,
            createdAt = conversation.CreatedAt,
            lastMessageAt = conversation.LastMessageAt,
            messageCount = conversation.MessageCount,
            messages = conversation.Messages.Select(message => new
            {
                sequence = message.Sequence,
                role = message.Role == ConversationRole.Assistant ? "assistant" : "user",
                text = message.Text,
                modelId = message.ModelId,
                correlationId = message.CorrelationId,
                createdAt = message.CreatedAt
            })
        });
    }

    private static async Task<IResult> DeleteAsync(
        Guid id,
        HttpContext context,
        IConversationStore store,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        var deleted = await store
            .DeleteAsync(id, caller.TenantId, caller.UserId, cancellationToken)
            .ConfigureAwait(false);

        return deleted
            ? TypedResults.NoContent()
            : Error.NotFound("conversation.not_found", "That conversation does not exist.")
                .ToProblem(context);
    }
}
