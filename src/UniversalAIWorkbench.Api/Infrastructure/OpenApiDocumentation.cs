using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Makes the generated OpenAPI document describe the API as it actually behaves.
///
/// Minimal APIs give routes, verbs and schemas for free. Three things they cannot infer are the
/// ones a reader most needs: that every endpoint requires a bearer token, what happens when a
/// caller lacks the permission, and what the platform is for. Those are added here, once, rather
/// than annotated onto thirty endpoints by hand - which is the version that goes stale.
/// </summary>
public static class OpenApiDocumentation
{
    private const string BearerScheme = "bearer";

    public static IServiceCollection AddWorkbenchOpenApi(this IServiceCollection services) =>
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer(DescribeApiAsync);
            options.AddOperationTransformer(DescribeStandardResponsesAsync);
        });

    /// <summary>
    /// Adds the title, the orientation a newcomer needs, and the bearer scheme.
    ///
    /// The security scheme is what turns the reference from a list of routes into something you
    /// can actually call: Scalar renders an authorisation box from it, so a reader can paste a
    /// token and try an endpoint rather than reading about it.
    /// </summary>
    private static Task DescribeApiAsync(
        OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
    {
        document.Info = new OpenApiInfo
        {
            Title = "AI Workbench API",
            Version = "v1",
            Description =
                """
                The HTTP surface of an agentic AI platform.

                **Everything needs a bearer token.** In development, get one from
                `POST /api/dev/token` - it is the only anonymous endpoint - then use the
                Authorize button above. A token carries a tenant, a user and roles; roles are
                expanded into permission claims when the token is validated.

                **Authorization is per permission, not per role.** Each endpoint requires a named
                permission such as `order.read` or `admin.manage`. A caller without it receives
                403 with a machine-readable `code`, not an empty body.

                **Failures are RFC 7807 ProblemDetails.** Every one carries a stable `code` and a
                `correlationId`. Match on the code rather than the message, which is written for
                people and may be reworded.

                **Some operations are asynchronous.** Starting a workflow returns 202 with an id;
                poll `GET /api/workflows/{id}` for its state. A run can pause for human approval
                and may legitimately stay paused for hours.
                """,
        };

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();

        document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            In = ParameterLocation.Header,
            Description =
                "A JWT from the development token endpoint, or from the configured identity "
                + "provider. Sent as: Authorization: Bearer <token>",
        };

        // Applied at the document level because the API defaults to closed - an endpoint is
        // authenticated unless it explicitly opts out, so describing it per endpoint would be
        // repeating the default thirty times.
        document.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(BearerScheme, document)] = [],
            },
        ];

        return Task.CompletedTask;
    }

    /// <summary>
    /// Documents the responses every endpoint can return but none of them declares.
    ///
    /// These come from middleware and the authorization pipeline rather than from any handler, so
    /// nothing in the endpoint's signature reveals them - and a reader who does not know they
    /// exist writes a client that mishandles all four.
    /// </summary>
    private static Task DescribeStandardResponsesAsync(
        OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        operation.Responses ??= new OpenApiResponses();

        // The token endpoint is the one door that is open; saying it needs a token would be wrong
        // and would send a reader in a circle looking for one.
        var anonymous = context.Description.RelativePath?.Contains("dev/token", StringComparison.OrdinalIgnoreCase) == true;

        if (!anonymous)
        {
            Describe(operation, "401", "No token, or a token that is expired or invalid.");
            Describe(operation, "403", "Authenticated, but the caller lacks the required permission.");
        }

        Describe(operation, "429", "Rate limited. AI endpoints share a small concurrency budget.");
        Describe(operation, "500", "Unexpected failure. The correlationId identifies it in the logs.");

        return Task.CompletedTask;
    }

    /// <summary>Adds a response only if the endpoint has not described that status itself.</summary>
    private static void Describe(OpenApiOperation operation, string status, string description)
    {
        if (operation.Responses!.ContainsKey(status))
        {
            return;
        }

        operation.Responses[status] = new OpenApiResponse
        {
            Description = description,
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["application/problem+json"] = new(),
            },
        };
    }
}
