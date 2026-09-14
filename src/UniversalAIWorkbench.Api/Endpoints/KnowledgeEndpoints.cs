using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using UniversalAIWorkbench.AI.Rag;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Endpoints;

public sealed record IndexDocumentRequest
{
    [Required]
    [StringLength(512, MinimumLength = 1)]
    public required string Name { get; init; }

    [Required]
    [StringLength(1_000_000, MinimumLength = 1)]
    public required string Content { get; init; }

    public string ContentType { get; init; } = "text/plain";

    /// <summary>Supply to add a version to an existing document rather than create a new one.</summary>
    public Guid? DocumentId { get; init; }

    public string? SourceUri { get; init; }
}

public sealed record KnowledgeSearchRequest
{
    [Required]
    [StringLength(2_000, MinimumLength = 2)]
    public required string Question { get; init; }
}

public static class KnowledgeEndpoints
{
    public static IEndpointRouteBuilder MapKnowledgeEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/api/knowledge")
            .WithTags("Knowledge")
            // Indexing and answering both run embeddings or a completion, so they share the AI budget.
            .RequireRateLimiting(RateLimiting.Ai);

        group.MapPost("/index", IndexAsync)
            .WithName("IndexDocument")
            .WithSummary("Indexes document content as a new version and makes it retrievable.");

        group.MapPost("/search", SearchAsync)
            .WithName("SearchKnowledge")
            .WithSummary("Returns the retrieved passages and their citations, without an LLM answer.");

        group.MapPost("/ask", AskAsync)
            .WithName("AskKnowledge")
            .WithSummary("Answers a question strictly from indexed knowledge, with citations.");

        return routes;
    }

    private static async Task<IResult> IndexAsync(
        [FromBody] IndexDocumentRequest request,
        HttpContext context,
        IngestionService ingestion,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.DocumentWrite))
        {
            return Error.Forbidden("document.write_denied", "You may not index documents.")
                .ToProblem(context);
        }

        var result = await ingestion.IngestAsync(
            new IngestionRequest(
                caller.TenantId,
                request.Name,
                request.ContentType,
                request.Content,
                caller.UserId,
                request.DocumentId,
                request.SourceUri),
            cancellationToken);

        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : result.Error!.ToProblem(context);
    }

    /// <summary>
    /// Retrieval without generation. Valuable on its own: it makes retrieval quality inspectable
    /// separately from answer quality, which is the only way to tell which of the two is at fault
    /// when an answer is poor.
    /// </summary>
    private static async Task<IResult> SearchAsync(
        [FromBody] KnowledgeSearchRequest request,
        HttpContext context,
        Retriever retriever,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.KnowledgeRead))
        {
            return Error.Forbidden("knowledge.read_denied", "You may not search the knowledge base.")
                .ToProblem(context);
        }

        var grounding = await retriever.RetrieveAsync(
            caller.TenantId, request.Question, caller.Roles, cancellationToken);

        return TypedResults.Ok(new
        {
            grounding.Citations,
            hasEvidence = grounding.HasEvidence,
            correlationId = caller.CorrelationId
        });
    }

    private static async Task<IResult> AskAsync(
        [FromBody] KnowledgeSearchRequest request,
        HttpContext context,
        GroundedAnswerService answering,
        TenantProvider tenantProvider,
        IHostEnvironment environment,
        CancellationToken cancellationToken)
    {
        var caller = CallerContextResolver.Resolve(context, environment);
        tenantProvider.Assign(caller.TenantId);

        if (!caller.Has(Permissions.KnowledgeRead))
        {
            return Error.Forbidden("knowledge.read_denied", "You may not query the knowledge base.")
                .ToProblem(context);
        }

        var result = await answering.AnswerAsync(request.Question, caller, cancellationToken);

        return result.IsSuccess
            ? TypedResults.Ok(result.Value)
            : result.Error!.ToProblem(context);
    }
}
