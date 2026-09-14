using FluentAssertions;
using UniversalAIWorkbench.Domain.Entities;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Rag;

/// <summary>
/// Who may read a document inside their own tenant.
///
/// Tenant isolation answers "whose data is this". It never answered "which of our own people should
/// see it", and until this existed any caller holding knowledge.read could retrieve every indexed
/// document in their tenant. Fine for a shared handbook, wrong the moment somebody uploads a salary
/// review.
///
/// The storage format carries the weight here, so it gets the tests. A role list stored as plain
/// text and matched by substring is a privilege escalation hiding in a string comparison.
/// </summary>
public class DocumentAccessTests
{
    [Fact]
    public void RolesAreStoredDelimiterWrapped()
    {
        // The whole reason the format is not a plain comma list. Wrapped, a containment test for
        // ",Admin," cannot match ",SuperAdmin,".
        Document.JoinRoles(["Admin", "Analyst"]).Should().Be(",Admin,Analyst,");
    }

    [Fact]
    public void ARoleTokenCannotMatchALongerRoleName()
    {
        // The escalation this format exists to prevent, stated as a test. Without the delimiters,
        // "Admin".Contains would be true of a document restricted to SuperAdmin.
        var stored = Document.JoinRoles(["SuperAdmin"])!;

        stored.Contains(Document.RoleMatchToken("Admin"), StringComparison.Ordinal)
            .Should().BeFalse();

        stored.Contains(Document.RoleMatchToken("SuperAdmin"), StringComparison.Ordinal)
            .Should().BeTrue();
    }

    [Fact]
    public void NoRolesStoresNull_NotAnEmptyString()
    {
        // Null is what the column means by "unrestricted". An empty string would still be a value,
        // and a predicate testing for one would have to know about both.
        Document.JoinRoles([]).Should().BeNull();
        Document.JoinRoles(null).Should().BeNull();
        Document.JoinRoles(["   "]).Should().BeNull();
    }

    [Fact]
    public void RolesAreDeduplicatedAndTrimmed()
    {
        Document.JoinRoles([" Admin ", "admin", "Analyst"]).Should().Be(",Admin,Analyst,");
    }

    [Fact]
    public void SplittingToleratesAnUnwrappedLegacyValue()
    {
        // Defensive: if a value ever reaches the column without the wrapper, reading it should
        // still yield the right roles rather than one role with stray commas.
        Document.SplitRoles("Admin,Analyst").Should().BeEquivalentTo("Admin", "Analyst");
        Document.SplitRoles(",Admin,Analyst,").Should().BeEquivalentTo("Admin", "Analyst");
    }

    [Fact]
    public void ADocumentDefaultsToTenantVisible()
    {
        // The behaviour that existed before restriction was possible. A document uploaded by a
        // client that knows nothing about visibility must keep working exactly as it did.
        var document = new Document
        {
            TenantId = "acme",
            Name = "Handbook",
            ContentType = "text/markdown",
            UploadedBy = "alice"
        };

        document.Visibility.Should().Be(DocumentVisibility.Tenant);
        document.AllowedRoleSet().Should().BeEmpty();
    }

    [Fact]
    public void RestrictedWithNoRolesIsReadableByNobody()
    {
        // The safe reading of "restricted to nothing" is nothing, not everything. Stated as a test
        // because the opposite is exactly the kind of default somebody adds later to fix a bug
        // report about a document nobody can see.
        var document = new Document
        {
            TenantId = "acme",
            Name = "Sealed",
            ContentType = "text/plain",
            UploadedBy = "alice",
            Visibility = DocumentVisibility.Restricted,
            AllowedRoles = null
        };

        document.AllowedRoleSet().Overlaps(["Admin", "Analyst", "Viewer"]).Should().BeFalse();
    }

    [Fact]
    public void RoleMatchingIsCaseInsensitive()
    {
        // Role names arrive from tokens issued by different providers and are not consistently
        // cased. A check that failed on case would deny access that was genuinely granted.
        var document = new Document
        {
            TenantId = "acme",
            Name = "Policy",
            ContentType = "text/plain",
            UploadedBy = "alice",
            Visibility = DocumentVisibility.Restricted,
            AllowedRoles = Document.JoinRoles(["Analyst"])
        };

        document.AllowedRoleSet().Overlaps(["analyst"]).Should().BeTrue();
    }
}
