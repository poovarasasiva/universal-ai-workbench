using UniversalAIWorkbench.Api.Infrastructure;

namespace UniversalAIWorkbench.Api.Setup;

internal static class WebApiSetup
{
    /// <summary>CORS for local development, error handling and the OpenAPI document.</summary>
    public static void AddWorkbenchWebApi(this WebApplicationBuilder builder)
    {
        // CORS is registered only in Development, for the Angular dev server. In production the UI is
        // served from the same origin as the API, so no cross-origin policy is needed - and a permissive
        // policy that exists only because it was convenient locally is how one ends up shipped.
        if (builder.Environment.IsDevelopment())
        {
            builder.Services.AddCors(cors => cors.AddPolicy(
                "frontend",
                policy => policy
                    .WithOrigins("http://localhost:4200")
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders("X-Correlation-Id", "Idempotency-Replayed", "Retry-After")));
        }

        // ---- API surface ---------------------------------------------------------
        builder.Services.AddProblemDetails();

        // Registered before the default handler so an exhausted token budget becomes 429 rather than 500.
        builder.Services.AddExceptionHandler<TokenQuotaExceptionHandler>();

        // Registered after the quota handler and before the default. Each handler answers for exactly one
        // condition and returns false for everything else, so order only decides which gets asked first.
        builder.Services.AddExceptionHandler<ConcurrencyExceptionHandler>();
        builder.Services.AddExceptionHandler<MalformedBodyExceptionHandler>();
        builder.Services.AddWorkbenchOpenApi();
    }
}
