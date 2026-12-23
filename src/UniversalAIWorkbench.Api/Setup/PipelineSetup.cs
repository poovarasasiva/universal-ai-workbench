using Scalar.AspNetCore;
using Serilog;
using UniversalAIWorkbench.Api.Infrastructure;

namespace UniversalAIWorkbench.Api.Setup;

internal static class PipelineSetup
{
    /// <summary>Middleware. The order is deliberate; read the comments before moving anything.</summary>
    public static void UseWorkbenchPipeline(this WebApplication app)
    {
        app.UseSerilogRequestLogging();
        app.UseMiddleware<CorrelationIdMiddleware>();

        if (app.Environment.IsDevelopment())
        {
            app.UseCors("frontend");
        }

        // Idempotency runs BEFORE rate limiting, deliberately.
        //
        // A replayed request is semantically the same operation as the original, which already paid its
        // token. It provokes no new work - it is a cache read - so charging it again would throttle a
        // correctly-retrying client faster than one that retries carelessly without a key, which is
        // precisely backwards.
        //
        // Everything that is not a replay falls through to the limiter and is charged normally, so the
        // budget still bounds real work. Volumetric floods of replayed keys are a packet-level concern
        // for the ingress or reverse proxy; application rate limiting here exists to bound expensive
        // work, not traffic.
        app.UseAuthentication();
        app.UseAuthorization();

        // After authentication, because before it there is no tenant claim to read. Labels the flow for
        // token metering only - it authorizes nothing, and every endpoint still resolves its own
        // CallerContext for that.
        app.UseMiddleware<AmbientTenantMiddleware>();

        app.UseMiddleware<IdempotencyMiddleware>();
        app.UseRateLimiter();

        // Consistent ProblemDetails for every unhandled failure; stack traces are logged, never returned.
        app.UseExceptionHandler();
        app.UseStatusCodePages();

        if (app.Environment.IsDevelopment())
        {
            // AllowAnonymous, and this was the bug rather than a nicety.
            //
            // The authorization fallback policy requires an authenticated caller for anything that does
            // not opt out, which is the right default and also applied to these two. So opening the API
            // reference in a browser - which has no bearer token - returned 401, and the documentation
            // appeared to be missing rather than protected.
            //
            // Safe because this block only runs in Development. In any other environment the reference is
            // not mapped at all.
            app.MapOpenApi().AllowAnonymous();
            app.MapScalarApiReference(options => options
                .WithTitle("AI Workbench API")
                // Pre-selects the auth scheme so the token box is visible without hunting for it.
                .AddPreferredSecuritySchemes("bearer")
                .WithTheme(ScalarTheme.BluePlanet))
                .AllowAnonymous();
        }
    }
}
