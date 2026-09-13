using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Infrastructure.Documents;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Documents;

/// <summary>
/// Path handling for the local store, exercised against a real temporary directory.
///
/// Tenants share a root and are separated by directory. That is containment rather than access
/// control - authorization happened long before anything reached storage - but it is the last
/// thing between a path-handling bug and another tenant's files.
/// </summary>
public sealed class LocalFileStorageTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), $"workbench-storage-{Guid.NewGuid():N}");

    private LocalFileStorage Storage() =>
        new(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Documents:StoragePath"] = _root })
                .Build(),
            NullLogger<LocalFileStorage>.Instance);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task StoresAFileUnderItsTenantDirectory()
    {
        var uri = await Storage().StoreAsync(
            "acme", "abc-v1-policy.pdf", new MemoryStream("hello"u8.ToArray()), CancellationToken.None);

        uri.Should().Be("file://acme/abc-v1-policy.pdf");
        File.Exists(Path.Combine(_root, "acme", "abc-v1-policy.pdf")).Should().BeTrue();
    }

    [Fact]
    public async Task ReadsBackWhatItWrote()
    {
        var storage = Storage();

        var uri = await storage.StoreAsync(
            "acme", "note.txt", new MemoryStream("contents"u8.ToArray()), CancellationToken.None);

        await using var stream = await storage.OpenAsync("acme", uri, CancellationToken.None);

        stream.Should().NotBeNull();
        using var reader = new StreamReader(stream!);
        (await reader.ReadToEndAsync()).Should().Be("contents");
    }

    [Fact]
    public async Task RefusesToOpenAnotherTenantsFile()
    {
        var storage = Storage();

        var contosoUri = await storage.StoreAsync(
            "contoso", "secret.txt", new MemoryStream("theirs"u8.ToArray()), CancellationToken.None);

        // The file exists and the path is inside the root. Only the tenant check stops this.
        var stream = await storage.OpenAsync("acme", contosoUri, CancellationToken.None);

        stream.Should().BeNull();
    }

    [Theory]
    // Rooted paths are the case Path.Combine silently collapses: combining the store root with an
    // absolute path yields the absolute path, and the root is simply gone.
    [InlineData("file:///etc/passwd")]
    [InlineData("file://C:/Windows/win.ini")]
    [InlineData("file://acme/../../../etc/passwd")]
    public async Task RefusesAStoredUriThatWouldLeaveTheRoot(string storageUri)
    {
        var stream = await Storage().OpenAsync("acme", storageUri, CancellationToken.None);

        stream.Should().BeNull();
    }

    [Fact]
    public async Task IgnoresAnInlineUriBecauseThereIsNoFile()
    {
        // What pasted content records. Not an error, just nothing to open.
        var stream = await Storage()
            .OpenAsync("acme", "inline://abc123/1", CancellationToken.None);

        stream.Should().BeNull();
    }

    [Fact]
    public async Task ReturnsNullForAFileThatIsNotThere()
    {
        var stream = await Storage()
            .OpenAsync("acme", "file://acme/never-written.txt", CancellationToken.None);

        stream.Should().BeNull();
    }

    [Fact]
    public async Task NeutralisesATraversalInTheFileName()
    {
        // The separators are what make a traversal, not the dots. SafeSegment keeps '.' - it is
        // part of every extension - and drops '/' and '\', so "../../etc/passwd" collapses into
        // the single flat filename "....etcpasswd" inside the tenant's own directory.
        //
        // So the property worth asserting is where the file landed, not whether the name still
        // contains dots. An earlier version of this test asserted the latter and failed on
        // perfectly correct behaviour.
        var uri = await Storage().StoreAsync(
            "acme", "../../etc/passwd", new MemoryStream("x"u8.ToArray()), CancellationToken.None);

        uri.Should().StartWith("file://acme/");

        var written = Directory.GetFiles(Path.Combine(_root, "acme"));

        written.Should().ContainSingle()
            .Which.Should().StartWith(Path.Combine(_root, "acme") + Path.DirectorySeparatorChar);

        // Nothing was created outside the tenant directory, which is the actual claim.
        Directory.GetDirectories(_root).Should().ContainSingle();
    }

    [Fact]
    public async Task NamesAFileWhoseNameIsNothingButDots()
    {
        // "..", "." and "..." would each resolve to a directory rather than a file. SafeSegment
        // replaces a segment that is entirely dots, so there is a real filename to write.
        var uri = await Storage().StoreAsync(
            "acme", "...", new MemoryStream("x"u8.ToArray()), CancellationToken.None);

        uri.Should().Be("file://acme/unnamed");
    }

    [Fact]
    public async Task KeepsTenantsInSeparateDirectories()
    {
        var storage = Storage();

        await storage.StoreAsync("acme", "same-name.txt", new MemoryStream("a"u8.ToArray()), CancellationToken.None);
        await storage.StoreAsync("contoso", "same-name.txt", new MemoryStream("c"u8.ToArray()), CancellationToken.None);

        // Same filename, two tenants, no collision - which is the point of the prefix.
        (await File.ReadAllTextAsync(Path.Combine(_root, "acme", "same-name.txt"))).Should().Be("a");
        (await File.ReadAllTextAsync(Path.Combine(_root, "contoso", "same-name.txt"))).Should().Be("c");
    }
}
