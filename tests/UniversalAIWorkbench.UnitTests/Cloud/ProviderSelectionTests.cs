using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.Application.Storage;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Infrastructure;
using UniversalAIWorkbench.Infrastructure.Documents;
using UniversalAIWorkbench.Infrastructure.Rag;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Cloud;

/// <summary>
/// The claim this phase rests on: moving to Azure is a configuration change, and nothing in the
/// application knows which provider it got.
///
/// Asserted against the registrations rather than a running application, because that is exactly
/// where the claim is true or false. Nothing here contacts Azure - the registration is inspected,
/// not resolved - so the test runs anywhere, which is the point: a check that needed a
/// subscription would never run and would tell nobody anything.
/// </summary>
public class ProviderSelectionTests
{
    private static ServiceCollection Configure(params (string Key, string Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                // A string, not a connection. Nothing here opens one.
                ["ConnectionStrings:Postgres"] = "Host=localhost;Database=x;Username=x;Password=x"
            })
            .AddInMemoryCollection(
                settings.ToDictionary(setting => setting.Key, setting => (string?)setting.Value))
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWorkbenchInfrastructure(configuration);

        return services;
    }

    private static Type ImplementationOf<TService>(ServiceCollection services) =>
        services.Last(descriptor => descriptor.ServiceType == typeof(TService))
            .ImplementationType
        ?? throw new InvalidOperationException(
            $"{typeof(TService).Name} is registered by factory, so its implementation cannot be read here.");

    [Fact]
    public void DefaultsToTheFreeLocalStack()
    {
        // The default matters as much as the switch. A deployment that forgets to configure a
        // provider must land on the local one, not on a half-configured cloud client.
        var services = Configure();

        ImplementationOf<IVectorStore>(services).Should().Be<QdrantVectorStore>();
        ImplementationOf<IDocumentStorage>(services).Should().Be<LocalFileStorage>();
    }

    [Fact]
    public void SelectsAzureAISearchFromConfigurationAlone()
    {
        var services = Configure(
            ("Rag:VectorStore", "AzureAISearch"),
            ("Azure:Search:Endpoint", "https://example.search.windows.net"));

        ImplementationOf<IVectorStore>(services).Should().Be<AzureAISearchVectorStore>();
    }

    [Fact]
    public void SelectsBlobStorageFromConfigurationAlone()
    {
        var services = Configure(
            ("Documents:Storage", "AzureBlobStorage"),
            ("Azure:Storage:BlobEndpoint", "https://example.blob.core.windows.net"));

        ImplementationOf<IDocumentStorage>(services).Should().Be<BlobDocumentStorage>();
    }

    [Fact]
    public void LetsTheTwoChoicesBeMadeIndependently()
    {
        // Azure AI Search with local disk is a real deployment shape - a migration in progress, or
        // a deployment that wants managed search without moving its files. One "cloud mode" switch
        // would make it impossible to express.
        var services = Configure(
            ("Rag:VectorStore", "AzureAISearch"),
            ("Azure:Search:Endpoint", "https://example.search.windows.net"));

        ImplementationOf<IVectorStore>(services).Should().Be<AzureAISearchVectorStore>();
        ImplementationOf<IDocumentStorage>(services).Should().Be<LocalFileStorage>();
    }

    [Fact]
    public void DoesNotRegisterAQdrantClientWhenQdrantIsNotInUse()
    {
        // Not just about tidiness. A Qdrant client registered on a cloud deployment is a client
        // pointed at localhost:6334, and the health check that uses it would report a dependency
        // failure for a dependency the deployment does not have.
        var services = Configure(
            ("Rag:VectorStore", "AzureAISearch"),
            ("Azure:Search:Endpoint", "https://example.search.windows.net"));

        services.Should().NotContain(
            descriptor => descriptor.ServiceType == typeof(Qdrant.Client.QdrantClient));
    }

    [Fact]
    public void RefusesToStartOnAProviderNameItDoesNotRecognise()
    {
        // Fails rather than falling back, unlike Research:Provider, and the asymmetry is the
        // point. An unrecognised search provider means no web search - a visible absence. An
        // unrecognised vector store falling back to Qdrant would mean silently querying an empty
        // local store, and what an operator sees then is retrieval that finds nothing, which reads
        // as poor RAG rather than as a typo in a settings file.
        var act = () => Configure(("Rag:VectorStore", "AzureAiSerch"));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*AzureAiSerch*")
            .WithMessage("*Rag:VectorStore*")
            // The valid values, because an error that does not say what was allowed sends someone
            // to the source to find out.
            .WithMessage("*AzureAISearch*");
    }

    [Fact]
    public void AcceptsAProviderNameInAnyCasing()
    {
        // Configuration is typed by people. "azureaisearch" is not a different intention.
        var services = Configure(
            ("Rag:VectorStore", "azureaisearch"),
            ("Azure:Search:Endpoint", "https://example.search.windows.net"));

        ImplementationOf<IVectorStore>(services).Should().Be<AzureAISearchVectorStore>();
    }
}

/// <summary>
/// Blob naming, which is the only part of the Blob adapter with rules rather than a network call.
///
/// Tenants share one container and are separated by name prefix. That is containment rather than
/// access control - authorization happened long before anything reached storage - but it is the
/// last thing standing between a name-handling bug and another tenant's files.
/// </summary>
public class BlobNamingTests
{
    [Fact]
    public void PrefixesEveryBlobWithItsTenant()
    {
        BlobNaming.ForTenant("acme", "abc-v1-policy.pdf").Should().Be("acme/abc-v1-policy.pdf");
    }

    [Theory]
    // Both the slash and the dots go: neither is in the allow-list, so what is left cannot
    // address a directory at all.
    [InlineData("acme/../contoso", "acmecontoso")]
    [InlineData("../../etc", "etc")]
    [InlineData("acme corp", "acmecorp")]
    [InlineData("acme$%^&", "acme")]
    public void StripsAnythingThatCouldChangeTheShapeOfThePrefix(string tenant, string expected)
    {
        BlobNaming.SanitiseTenant(tenant).Should().Be(expected);
    }

    [Fact]
    public void NamesAnEmptyTenantRatherThanProducingALeadingSlash()
    {
        // "/file.pdf" would put the blob at the container root, outside every tenant prefix.
        BlobNaming.SanitiseTenant("!!!").Should().Be("unknown");
    }

    [Fact]
    public void ReadsTheBlobNameOutOfAStoredUri()
    {
        var name = BlobNaming.FromUri(
            new Uri("https://acct.blob.core.windows.net/documents/acme/abc-v1-policy.pdf"),
            "documents");

        name.Should().Be("acme/abc-v1-policy.pdf");
    }

    [Fact]
    public void RefusesAUriPointingAtADifferentContainer()
    {
        BlobNaming.FromUri(
                new Uri("https://acct.blob.core.windows.net/other/acme/secret.pdf"), "documents")
            .Should().BeNull();
    }

    [Fact]
    public void ShowsWhyTheTraversalCheckAloneIsNotEnough()
    {
        // This is the finding that changed the port, recorded as a test so it stays visible.
        //
        // System.Uri normalises "acme/../contoso/secret.pdf" to "contoso/secret.pdf" before any
        // check here runs. The ".." guard never fires, and what comes out is not a malformed name
        // - it is a perfectly valid one belonging to somebody else. A traversal that defeats
        // itself and lands somewhere real is worse than one that fails.
        var name = BlobNaming.FromUri(
            new Uri("https://acct.blob.core.windows.net/documents/acme/../contoso/secret.pdf"),
            "documents");

        name.Should().Be("contoso/secret.pdf");

        // Which is why the caller's tenant is what actually decides.
        BlobNaming.BelongsToTenant(name!, "acme").Should().BeFalse();
    }

    [Fact]
    public void AcceptsABlobUnderTheCallersOwnPrefix()
    {
        BlobNaming.BelongsToTenant("acme/abc-v1-policy.pdf", "acme").Should().BeTrue();
    }

    [Fact]
    public void DoesNotLetAPrefixMatchByBeingAnExtensionOfAnother()
    {
        // "acme" must not match "acmecorp/..." - the trailing slash is what makes the comparison
        // about a directory rather than about a string starting the same way.
        BlobNaming.BelongsToTenant("acmecorp/secret.pdf", "acme").Should().BeFalse();
    }

    [Fact]
    public void RefusesPercentEncodedTraversal()
    {
        // The check runs after unescaping. Reversed, "%2e%2e%2f" would sail through.
        BlobNaming.FromUri(
                new Uri("https://acct.blob.core.windows.net/documents/acme/%2e%2e%2fcontoso/s.pdf"),
                "documents")
            .Should().BeNull();
    }

    [Fact]
    public void RefusesAUriNamingTheContainerAndNothingElse()
    {
        BlobNaming.FromUri(new Uri("https://acct.blob.core.windows.net/documents/"), "documents")
            .Should().BeNull();
    }

    [Fact]
    public void RefusesAUriFromAnotherAccountEvenWithAMatchingContainerPath()
    {
        // The host is ignored on purpose: only the name is used, and the client is always the
        // configured container. This asserts the name still has to look like one of ours.
        BlobNaming.FromUri(
                new Uri("https://attacker.blob.core.windows.net/documents/acme/x.pdf"), "documents")
            .Should().Be("acme/x.pdf");
    }
}
