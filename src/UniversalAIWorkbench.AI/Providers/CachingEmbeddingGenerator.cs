using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Observability;
using UniversalAIWorkbench.Application.Quotas;

namespace UniversalAIWorkbench.AI.Providers;

/// <summary>
/// Remembers embeddings so the same text is not embedded twice.
///
/// Embedding is the expensive half of ingestion and it is perfectly deterministic: the same text
/// through the same model is the same vector, every time. Re-uploading a document with one
/// paragraph changed currently re-embeds every unchanged chunk in it, which on local hardware is
/// most of the minutes and all of the fan noise.
///
/// **No response cache.** A chat answer is not deterministic and caching it would serve one
/// person's answer to another - who may have different permissions, a different tenant and a
/// different question that happened to hash the same way. Embeddings are safe to reuse precisely
/// because they are a pure function of the text; nothing about the caller is in them.
///
/// A cache miss is never an error. When Redis is absent, slow or wrong, this generates the
/// embedding as it always would - a caching layer that could fail ingestion would be a
/// performance optimisation with an outage attached.
/// </summary>
public sealed class CachingEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly IEmbeddingGenerator<string, Embedding<float>> _inner;
    private readonly IDistributedCache _cache;
    private readonly IOptionsMonitor<AiOptions> _options;
    private readonly ILogger<CachingEmbeddingGenerator> _logger;

    public CachingEmbeddingGenerator(
        IEmbeddingGenerator<string, Embedding<float>> inner,
        IDistributedCache cache,
        IOptionsMonitor<AiOptions> options,
        ILogger<CachingEmbeddingGenerator> logger)
    {
        _inner = inner;
        _cache = cache;
        _options = options;
        _logger = logger;
    }

    public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var texts = values as IList<string> ?? values.ToList();

        if (texts.Count == 0)
        {
            return await _inner.GenerateAsync(texts, options, cancellationToken).ConfigureAwait(false);
        }

        var routing = _options.CurrentValue.Models;
        var results = new Embedding<float>?[texts.Count];

        // Which ones we still have to generate. A batch is usually a mix - a re-uploaded document
        // is almost entirely cached with a few changed chunks - and generating the whole batch
        // because one chunk missed would throw away the point.
        var missing = new List<int>();

        for (var index = 0; index < texts.Count; index++)
        {
            var cached = await ReadAsync(Key(texts[index], routing), cancellationToken)
                .ConfigureAwait(false);

            if (cached is null)
            {
                missing.Add(index);
            }
            else
            {
                results[index] = new Embedding<float>(cached);
            }
        }

        WorkbenchTelemetry.EmbeddingCacheHits.Add(texts.Count - missing.Count);
        WorkbenchTelemetry.EmbeddingCacheMisses.Add(missing.Count);

        if (missing.Count > 0)
        {
            var generated = await _inner
                .GenerateAsync(missing.Select(index => texts[index]), options, cancellationToken)
                .ConfigureAwait(false);

            var produced = generated.ToList();

            // Matched by position, which is the contract every embedding provider follows. A
            // provider that returned a different count has done something this code cannot
            // silently paper over, so the mismatch is left to fail loudly rather than be zipped
            // into the wrong slots.
            for (var offset = 0; offset < missing.Count && offset < produced.Count; offset++)
            {
                var index = missing[offset];
                results[index] = produced[offset];

                await WriteAsync(Key(texts[index], routing), produced[offset].Vector, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var embeddings = new GeneratedEmbeddings<Embedding<float>>();

        foreach (var embedding in results)
        {
            if (embedding is null)
            {
                // Only reachable if the provider returned fewer vectors than texts. Better to say
                // so than to hand back a short list that the caller will index by position.
                throw new InvalidOperationException(
                    "The embedding provider returned fewer vectors than it was given texts.");
            }

            embeddings.Add(embedding);
        }

        return embeddings;
    }

    /// <summary>
    /// The cache key: tenant, embedding version, model, and a hash of the text.
    /// </summary>
    /// <remarks>
    /// The version and model are in the key because a vector from a different model is not a
    /// cheaper answer, it is a wrong one - mixing them silently degrades every search that reads
    /// the result. Bumping EmbeddingVersion invalidates the cache for the same reason it forces a
    /// re-index.
    ///
    /// The tenant is in the key too, and that costs real hit rate on common text. Without it, the
    /// time a request takes would depend on whether some other tenant had already embedded the
    /// identical text - a confirmation oracle for exact document contents, which is a poor trade
    /// for saving a model call on boilerplate.
    /// </remarks>
    private static string Key(string text, ModelRoutingOptions routing)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

        return $"emb:{AmbientTenant.Current ?? "system"}:{routing.EmbeddingVersion}:{routing.Embedding}:{hash}";
    }

    private async Task<float[]?> ReadAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await _cache.GetAsync(key, cancellationToken).ConfigureAwait(false);

            if (bytes is null || bytes.Length == 0 || bytes.Length % sizeof(float) != 0)
            {
                return null;
            }

            var vector = new float[bytes.Length / sizeof(float)];

            for (var index = 0; index < vector.Length; index++)
            {
                vector[index] = BinaryPrimitives.ReadSingleLittleEndian(
                    bytes.AsSpan(index * sizeof(float), sizeof(float)));
            }

            return vector;
        }
        catch (Exception ex)
        {
            // A cache that cannot be read is a cache miss, not a failure. Debug rather than
            // warning: if Redis is down this fires on every chunk of every document, and a log
            // that drowns itself is worse than the outage it is reporting.
            _logger.LogDebug(ex, "The embedding cache could not be read.");
            return null;
        }
    }

    private async Task WriteAsync(
        string key, ReadOnlyMemory<float> vector, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = new byte[vector.Length * sizeof(float)];

            for (var index = 0; index < vector.Length; index++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(
                    bytes.AsSpan(index * sizeof(float), sizeof(float)), vector.Span[index]);
            }

            // No expiry. The key already contains everything that could make the value wrong -
            // model, version, text - so a stale entry is not possible, only an unused one. Redis
            // evicts by memory pressure, which is the right policy for something whose only cost
            // is that it might not be there.
            await _cache.SetAsync(key, bytes, new DistributedCacheEntryOptions(), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The embedding cache could not be written.");
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this)
            ? this
            : _inner.GetService(serviceType, serviceKey);

    public void Dispose() => _inner.Dispose();
}
