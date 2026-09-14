using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Common;

namespace UniversalAIWorkbench.AI.Structured;

/// <summary>
/// Produces validated, strongly-typed results from a model.
///
/// Nothing the model emits is trusted. Output is parsed against a schema, then validated against
/// the type own DataAnnotations, and only a value that passes both is returned. On failure the
/// model gets exactly one repair attempt with the specific error fed back, then the call fails
/// cleanly.
///
/// One repair, not a loop: if a model cannot produce the shape when told precisely what was wrong,
/// further attempts mostly burn tokens and latency. A deterministic failure the caller can handle
/// is more useful than an unbounded retry that eventually returns something plausible-looking.
/// </summary>
public sealed class StructuredOutputService
{
    private readonly IOptionsMonitor<AiOptions> _aiOptions;
    private readonly ILogger<StructuredOutputService> _logger;
    private readonly IModelCapabilityRegistry _capabilities;

    public StructuredOutputService(
        IOptionsMonitor<AiOptions> aiOptions, ILogger<StructuredOutputService> logger,
        IModelCapabilityRegistry capabilities)
    {
        _aiOptions = aiOptions;
        _logger = logger;
        _capabilities = capabilities;
    }

    public async Task<Result<T>> GenerateAsync<T>(
        IChatClient client,
        IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken,
        ChatOptions? options = null)
        where T : class
    {
        options = ApplyDefaults(options);
        var conversation = messages.ToList();

        var first = await TryOnceAsync<T>(client, conversation, options, cancellationToken)
            .ConfigureAwait(false);

        if (first.IsSuccess)
        {
            return first;
        }

        _logger.LogWarning(
            "Structured output for {Type} failed validation ({Code}); attempting one repair.",
            typeof(T).Name, first.Error!.Code);

        // The model is told exactly what was wrong. A generic "try again" produces the same
        // malformed output a second time.
        conversation.Add(new ChatMessage(
            ChatRole.User,
            $"""
             Your previous response could not be used: {first.Error.Message}

             Respond again with ONLY a valid JSON object matching the required schema.
             Do not include explanation, commentary, or markdown fences.
             """));

        var repaired = await TryOnceAsync<T>(client, conversation, options, cancellationToken)
            .ConfigureAwait(false);

        if (!repaired.IsSuccess)
        {
            _logger.LogError(
                "Structured output for {Type} failed after repair: {Code}.",
                typeof(T).Name, repaired.Error!.Code);
        }

        return repaired;
    }

    /// <summary>
    /// Applies the configured output ceiling and a low temperature to every structured call.
    ///
    /// An unbounded structured response is a real risk, not a theoretical one: a model that starts
    /// enumerating evidence has no natural stopping point, and the cost and latency of that scale
    /// with however much it decides to produce. Bounding it makes a runaway generation a truncated
    /// response that fails validation - a clean, fast failure - rather than a request that simply
    /// does not come back.
    ///
    /// Temperature is pinned low because sampling variety has no value when the goal is to conform
    /// to a fixed schema; it only increases the chance of malformed output.
    /// </summary>
    private ChatOptions ApplyDefaults(ChatOptions? options)
    {
        var configured = _aiOptions.CurrentValue;

        if (options is null)
        {
            return new ChatOptions
            {
                MaxOutputTokens = configured.MaxOutputTokens,
                Temperature = 0.1f
            };
        }

        options.MaxOutputTokens ??= configured.MaxOutputTokens;
        options.Temperature ??= 0.1f;

        return options;
    }

    private async Task<Result<T>> TryOnceAsync<T>(
        IChatClient client,
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            ChatResponse<T> response;

            // The options this service builds do not name a model - the client already knows which
            // one it is - so ask the client. Recording under a placeholder would file every
            // provider's behaviour under one key and teach the registry nothing.
            var modelId = options?.ModelId
                ?? (client.GetService(typeof(ChatClientMetadata)) as ChatClientMetadata)?.DefaultModelId
                ?? "unknown";

            // Asked before trying. The platform used to make a constrained request on every
            // structured call, have it refused, and retry unconstrained - correct, and one wasted
            // model round trip every time for the entire life of the process. Once a provider has
            // refused a schema we know it will refuse the next one, so we go straight to the path
            // that works.
            if (_capabilities.SupportsStructuredOutput(modelId) == false)
            {
                return await TryUnconstrainedAsync<T>(client, messages, options, cancellationToken)
                    .ConfigureAwait(false);
            }

            try
            {
                response = await client
                    .GetResponseAsync<T>(messages, options, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                // Recorded on success too, so an operator who wrongly configured a capable model
                // as incapable is corrected by what actually happened.
                _capabilities.ObserveStructuredOutput(modelId, supported: true);
            }
            catch (Exception ex) when (IsSchemaRejection(ex))
            {
                // Remembered for this process only. Never persisted: a provider upgrade should be
                // picked up on the next restart rather than remembered as broken for ever.
                _capabilities.ObserveStructuredOutput(modelId, supported: false);

                // The provider accepted the request but could not compile the schema into its
                // constrained decoder. Local runtimes support a narrower JSON Schema subset than
                // hosted ones, and which constructs are rejected is not discoverable up front.
                //
                // Falling back to asking for JSON in the prompt keeps the workflow alive on a
                // provider with weaker support. Validation afterwards is unchanged, so the result
                // is held to exactly the same standard - only the enforcement moves from the
                // decoder to our validator.
                _logger.LogWarning(
                    "The provider rejected the schema for {Type}; retrying without constrained decoding.",
                    typeof(T).Name);

                return await TryUnconstrainedAsync<T>(client, messages, options, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (!response.TryGetResult(out var value) || value is null)
            {
                return Error.Validation(
                    "structured.unparseable",
                    "The response was not a JSON object matching the required schema.");
            }

            // Schema conformance is not correctness. A field can be the right type and still be
            // out of range or empty, so the type own constraints are enforced as well.
            var validationResults = new List<ValidationResult>();
            if (!Validator.TryValidateObject(
                    value, new ValidationContext(value), validationResults, validateAllProperties: true))
            {
                var detail = string.Join("; ", validationResults.Select(result => result.ErrorMessage));
                return Error.Validation("structured.invalid", detail);
            }

            return Result<T>.Success(value);
        }
        catch (JsonException ex)
        {
            return Error.Validation("structured.invalid_json", $"The response was not valid JSON: {ex.Message}");
        }
        catch (NotSupportedException)
        {
            // The client does not implement constrained decoding at all.
            return await TryUnconstrainedAsync<T>(client, messages, options, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Asks for JSON in the prompt and parses it ourselves. Used only when the provider cannot
    /// enforce the schema itself.
    /// </summary>
    private async Task<Result<T>> TryUnconstrainedAsync<T>(
        IChatClient client,
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        CancellationToken cancellationToken)
        where T : class
    {
        var schema = AIJsonUtilities.CreateJsonSchema(typeof(T));

        var prompted = messages.Append(new ChatMessage(
            ChatRole.User,
            $"""
             Respond with ONLY a JSON object matching this schema. No prose, no markdown fences.

             {schema}
             """)).ToList();

        var response = await client
            .GetResponseAsync(prompted, options, cancellationToken)
            .ConfigureAwait(false);

        var json = ExtractJsonObject(response.Text);
        if (json is null)
        {
            return Error.Validation(
                "structured.unparseable", "The response did not contain a JSON object.");
        }

        T? value;

        try
        {
            value = JsonSerializer.Deserialize<T>(json, AIJsonUtilities.DefaultOptions);
        }
        catch (JsonException ex)
        {
            return Error.Validation("structured.invalid_json", $"The response was not valid JSON: {ex.Message}");
        }

        if (value is null)
        {
            return Error.Validation("structured.unparseable", "The response deserialized to nothing.");
        }

        var validationResults = new List<ValidationResult>();
        if (!Validator.TryValidateObject(
                value, new ValidationContext(value), validationResults, validateAllProperties: true))
        {
            return Error.Validation(
                "structured.invalid",
                string.Join("; ", validationResults.Select(result => result.ErrorMessage)));
        }

        return Result<T>.Success(value);
    }

    /// <summary>
    /// Pulls the outermost JSON object out of a response, tolerating the markdown fences and
    /// leading commentary that models add despite being told not to.
    /// </summary>
    private static string? ExtractJsonObject(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');

        return start >= 0 && end > start ? text[start..(end + 1)] : null;
    }

    /// <summary>
    /// Identifies a provider refusing the schema itself, as opposed to a transport or model
    /// failure. Matched on message content because providers surface this as a generic 400 rather
    /// than a distinguishable exception type.
    /// </summary>
    private static bool IsSchemaRejection(Exception ex)
    {
        var message = ex.Message;

        return message.Contains("grammar", StringComparison.OrdinalIgnoreCase)
            || message.Contains("schema", StringComparison.OrdinalIgnoreCase)
            || message.Contains("samplers", StringComparison.OrdinalIgnoreCase);
    }
}
