using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.AI.Providers;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.UnitTests.Chat;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Providers;

/// <summary>
/// Not embedding the same text twice.
///
/// The case worth the most care is a partly-cached batch: a re-uploaded document is almost
/// entirely cached with a few changed chunks, and the vectors coming back from the provider then
/// have to be put back in the right places. Getting that wrong does not throw - it silently
/// attaches the wrong vector to a chunk, and every search over that document is quietly worse.
/// </summary>
public class CachingEmbeddingGeneratorTests
{
    [Fact]
    public async Task GeneratesOnceAndServesTheSecondTimeFromCache()
    {
        var inner = new CountingGenerator();
        var generator = Create(inner);

        var first = await generator.GenerateAsync(["hello"]);
        var second = await generator.GenerateAsync(["hello"]);

        inner.Calls.Should().Be(1, "the second request should not reach the provider");

        second[0].Vector.ToArray().Should().Equal(first[0].Vector.ToArray());
    }

    [Fact]
    public async Task OnlyGeneratesTheChunksItDoesNotHave()
    {
        // The re-uploaded document. Generating the whole batch because one chunk changed would
        // throw away the entire point of caching.
        var inner = new CountingGenerator();
        var generator = Create(inner);

        await generator.GenerateAsync(["a", "b", "c"]);
        inner.LastBatch.Should().Equal("a", "b", "c");

        await generator.GenerateAsync(["a", "changed", "c"]);

        inner.LastBatch.Should().Equal("changed");
        inner.Calls.Should().Be(2);
    }

    [Fact]
    public async Task PutsGeneratedVectorsBackInTheRightPlaces()
    {
        // The silent corruption. The provider only sees the misses, so its results are indexed
        // 0..n over a different list than the caller's - and a naive zip attaches "b"'s vector to
        // whichever chunk happened to be second.
        var inner = new CountingGenerator();
        var generator = Create(inner);

        // Seed the cache for the middle item only.
        await generator.GenerateAsync(["middle"]);

        var result = await generator.GenerateAsync(["first", "middle", "last"]);

        // Each generator vector encodes its own text, so a misplacement is visible.
        result[0].Vector.ToArray()[0].Should().Be(CountingGenerator.Encode("first"));
        result[1].Vector.ToArray()[0].Should().Be(CountingGenerator.Encode("middle"));
        result[2].Vector.ToArray()[0].Should().Be(CountingGenerator.Encode("last"));
    }

    [Fact]
    public async Task ADifferentEmbeddingVersionIsADifferentCacheEntry()
    {
        // A vector from another model is not a cheaper answer, it is a wrong one, and mixing them
        // degrades every search that reads the result.
        var inner = new CountingGenerator();
        var options = new StaticOptionsMonitor<AiOptions>(new AiOptions());
        var cache = Cache();

        var v1 = new CachingEmbeddingGenerator(
            inner, cache, options, NullLogger<CachingEmbeddingGenerator>.Instance);

        await v1.GenerateAsync(["hello"]);

        var bumped = new AiOptions();
        bumped.Models.EmbeddingVersion = "v2";

        var v2 = new CachingEmbeddingGenerator(
            inner,
            cache,
            new StaticOptionsMonitor<AiOptions>(bumped),
            NullLogger<CachingEmbeddingGenerator>.Instance);

        await v2.GenerateAsync(["hello"]);

        inner.Calls.Should().Be(2, "bumping the embedding version must invalidate the cache");
    }

    [Fact]
    public async Task ACacheThatThrowsIsJustAMiss()
    {
        // A caching layer that could fail ingestion would be a performance optimisation with an
        // outage attached.
        var inner = new CountingGenerator();

        var generator = new CachingEmbeddingGenerator(
            inner,
            new BrokenCache(),
            new StaticOptionsMonitor<AiOptions>(new AiOptions()),
            NullLogger<CachingEmbeddingGenerator>.Instance);

        var result = await generator.GenerateAsync(["hello"]);

        result.Should().HaveCount(1);
        inner.Calls.Should().Be(1);
    }

    [Fact]
    public async Task AnEmptyBatchAsksForNothing()
    {
        var inner = new CountingGenerator();

        var result = await Create(inner).GenerateAsync([]);

        result.Should().BeEmpty();
    }

    private static CachingEmbeddingGenerator Create(IEmbeddingGenerator<string, Embedding<float>> inner) =>
        new(inner,
            Cache(),
            new StaticOptionsMonitor<AiOptions>(new AiOptions()),
            NullLogger<CachingEmbeddingGenerator>.Instance);

    private static IDistributedCache Cache() =>
        new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(
            Options.Create(new MemoryDistributedCacheOptions()));

    /// <summary>Counts calls and encodes the text into the vector, so misplacement is detectable.</summary>
    private sealed class CountingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public int Calls { get; private set; }

        public List<string> LastBatch { get; private set; } = [];

        public static float Encode(string text) => text.Length * 1000 + text[0];

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastBatch = values.ToList();

            var embeddings = new GeneratedEmbeddings<Embedding<float>>();

            foreach (var value in LastBatch)
            {
                embeddings.Add(new Embedding<float>(new float[] { Encode(value), 0.5f }));
            }

            return Task.FromResult(embeddings);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }

    private sealed class BrokenCache : IDistributedCache
    {
        public byte[]? Get(string key) => throw new InvalidOperationException("no cache");

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
            throw new InvalidOperationException("no cache");

        public void Refresh(string key) { }

        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Remove(string key) { }

        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) { }

        public Task SetAsync(
            string key, byte[] value, DistributedCacheEntryOptions options,
            CancellationToken token = default) =>
            throw new InvalidOperationException("no cache");
    }
}
