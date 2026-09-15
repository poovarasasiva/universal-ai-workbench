using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Architecture;

/// <summary>
/// The Dockerfile knows about every project the API needs.
///
/// Written after CI failed on something the local verify script structurally cannot catch: it never
/// builds the container image. The Dockerfile copies each csproj individually before restoring - a
/// deliberate choice, because it lets the restore layer cache across source changes - and adding the
/// first module project silently broke it. The build failed with NETSDK1004 for a project restore
/// had never heard of, minutes into CI, long after "all green" locally.
///
/// The alternative fixes were both worse. Copying the whole source tree before restore removes the
/// cache that makes CI builds quick; adding a container build to verify.ps1 makes the local loop
/// much slower on a machine already short of memory. This costs milliseconds and fails in the right
/// place.
/// </summary>
public class DockerfileTests
{
    [Fact]
    public void EveryProjectUnderSrcIsCopiedBeforeRestore()
    {
        var root = RepositoryRoot();
        var dockerfile = File.ReadAllText(Path.Combine(root, "src", "UniversalAIWorkbench.Api", "Dockerfile"));

        // Only the part before the restore matters. Anything copied afterwards is too late to be
        // part of it, which is exactly the failure being guarded against.
        var restoreAt = dockerfile.IndexOf("RUN dotnet restore", StringComparison.Ordinal);
        restoreAt.Should().BeGreaterThan(0, because: "the Dockerfile must restore before it publishes");

        var beforeRestore = dockerfile[..restoreAt];

        var copied = Regex.Matches(beforeRestore, @"COPY src/(?<project>[^/\s]+)/\*\.csproj")
            .Select(match => match.Groups["project"].Value)
            .ToHashSet(StringComparer.Ordinal);

        var projects = Directory
            .GetDirectories(Path.Combine(root, "src"))
            .Where(directory => Directory.GetFiles(directory, "*.csproj").Length > 0)
            .Select(Path.GetFileName)
            .Select(name => name!)
            .ToList();

        projects.Should().NotBeEmpty(because: "the test must be looking at the right directory");

        var missing = projects.Where(project => !copied.Contains(project)).ToList();

        missing.Should().BeEmpty(
            because: "a project the Dockerfile does not copy fails the image build with NETSDK1004, "
                + "which only shows up in CI");
    }

    /// <summary>
    /// Walks up from the test binary until the solution file appears.
    ///
    /// The test runs from bin/Debug/net10.0, and hard-coding the number of levels up is the kind of
    /// thing that breaks when the output path changes for an unrelated reason.
    /// </summary>
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && directory.GetFiles("*.slnx").Length == 0)
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull(because: "the tests must run from inside the repository");

        return directory!.FullName;
    }
}
