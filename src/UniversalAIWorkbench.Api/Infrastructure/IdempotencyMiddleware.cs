using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;
using System.Text.Json;

namespace UniversalAIWorkbench.Api.Infrastructure;

/// <summary>
/// Makes state-changing requests safe to retry.
///
/// Retries are not an edge case in an agentic system: a model retries, a client retries, a
/// resilience policy retries, and a user who sees a timeout presses the button again. Without
/// this, "cancel the order" submitted twice starts two workflow runs and raises two approval
/// requests for one intention.
///
/// A replayed key returns the original response rather than re-executing. The stored response is
/// keyed by tenant and user as well as the key itself, so one caller cannot read another
/// caller's response by guessing a key, and two tenants using the same key do not collide.
/// </summary>
public sealed class IdempotencyMiddleware
{
    public const string HeaderName = "Idempotency-Key";

    /// <summary>
    /// Long enough to cover realistic retry behaviour - a client backing off, a user returning to
    /// a stalled tab - without keeping response bodies indefinitely.
    /// </summary>
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    private const int MaxKeyLength = 128;
    private const int MaxCachedBodyBytes = 64 * 1024;

    private readonly RequestDelegate _next;
    private readonly ILogger<IdempotencyMiddleware> _logger;

    public IdempotencyMiddleware(RequestDelegate next, ILogger<IdempotencyMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, IDistributedCache cache, IHostEnvironment environment)
    {
        // Only methods that change state need this. Applying it to reads would cache responses
        // that are supposed to reflect current data.
        if (!HttpMethods.IsPost(context.Request.Method) && !HttpMethods.IsDelete(context.Request.Method))
        {
            await _next(context);
            return;
        }

        if (!context.Request.Headers.TryGetValue(HeaderName, out var header))
        {
            await _next(context);
            return;
        }

        var key = header.ToString();

        if (!IsWellFormedKey(key))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                title = "Invalid idempotency key",
                status = StatusCodes.Status400BadRequest,
                detail =
                    $"{HeaderName} must be 1 to {MaxKeyLength} characters of letters, digits, "
                    + "'.', '-', '_' or ':'.",
                code = "idempotency.invalid_key"
            });

            return;
        }

        var caller = CallerContextResolver.Resolve(context, environment);
        var cacheKey = BuildCacheKey(caller.TenantId, caller.UserId, context.Request.Path, key);

        var cached = await cache.GetStringAsync(cacheKey, context.RequestAborted);

        if (cached is not null)
        {
            var replay = JsonSerializer.Deserialize<StoredResponse>(cached);

            if (replay is not null)
            {
                _logger.LogInformation(
                    "Replaying idempotent response for key {Key} on {Path}.", key, context.Request.Path);

                context.Response.StatusCode = replay.StatusCode;
                context.Response.ContentType = replay.ContentType;

                // Marked so a client can tell a replay from a fresh execution. Without it, a
                // caller cannot distinguish "it worked twice" from "it worked once".
                context.Response.Headers["Idempotency-Replayed"] = "true";

                await context.Response.WriteAsync(replay.Body, context.RequestAborted);
                return;
            }
        }

        // Buffer the response so it can be stored after the pipeline has produced it.
        var originalBody = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;

        try
        {
            await _next(context);

            buffer.Position = 0;

            // leaveOpen, and disposed - both parts matter, and the previous version had neither.
            //
            // A StreamReader closes its underlying stream when disposed, so the obvious "fix" for
            // an undisposed reader here - wrapping it in a using - would close the buffer that the
            // next two lines read from, and the response body would be lost. The old code was
            // correct only because nothing disposed the reader, which is a property of an absent
            // statement rather than a stated intention.
            string body;

            using (var reader = new StreamReader(
                buffer, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
            {
                body = await reader.ReadToEndAsync(context.RequestAborted);
            }

            buffer.Position = 0;
            await buffer.CopyToAsync(originalBody, context.RequestAborted);

            // Only successful responses are stored. Replaying a failure would prevent a legitimate
            // retry of something that never actually happened - the precise case a retry is for.
            if (context.Response.StatusCode is >= 200 and < 300 && body.Length <= MaxCachedBodyBytes)
            {
                var stored = JsonSerializer.Serialize(new StoredResponse(
                    context.Response.StatusCode,
                    context.Response.ContentType ?? "application/json",
                    body));

                await cache.SetStringAsync(
                    cacheKey,
                    stored,
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Retention },
                    context.RequestAborted);
            }
        }
        finally
        {
            context.Response.Body = originalBody;
        }
    }

    /// <summary>
    /// <summary>
    /// Whether a client-supplied idempotency key is one this service will accept.
    ///
    /// An allow-list of characters, not only a length check, and the reason is what the key does
    /// next: it is logged. A key containing a carriage return and a newline can write what looks
    /// like a second log entry, of the reader's choosing - the reader here being whoever is
    /// investigating an incident. Serilog's JSON formatter escapes it in the file sink, but the
    /// console sink renders a template, and no log line should depend on which sink happens to be
    /// configured for its integrity.
    ///
    /// Constraining the input is better than escaping it at the point of logging, because there is
    /// one place that reads the header and an unbounded number of places a value might eventually
    /// be written. An idempotency key is an opaque token - a UUID, a request id - so nothing
    /// legitimate needs a character outside this set.
    /// </summary>
    private static bool IsWellFormedKey(string key) =>
        key.Length is > 0 and <= MaxKeyLength
        && key.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_' or ':');

    /// <summary>
    /// Includes the path so the same key used for two different operations does not collide, and
    /// hashes the whole thing so a key chosen by a client cannot shape the cache key structure.
    /// </summary>
    private static string BuildCacheKey(string tenantId, string userId, string path, string key)
    {
        var material = $"{tenantId}|{userId}|{path}|{key}";
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));

        return $"idem:{hash}";
    }

    private sealed record StoredResponse(int StatusCode, string ContentType, string Body);
}
