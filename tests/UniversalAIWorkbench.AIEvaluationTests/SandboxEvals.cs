using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Execution;
using UniversalAIWorkbench.Infrastructure.Execution;
using Xunit;

namespace UniversalAIWorkbench.AIEvaluationTests;

/// <summary>
/// The code sandbox, exercised against a real Docker daemon.
///
/// These are the tests that matter most in this codebase and they cannot be unit tests: the
/// security properties are enforced by the container runtime, not by C#, so a mocked runner would
/// assert that the flags were passed rather than that they worked. "No network" is a claim until
/// something tries to open a socket and fails.
///
/// Skipped when Docker is not reachable, so a machine without it does not fail a build for the
/// wrong reason.
/// </summary>
public sealed class SandboxEvals
{
    private static readonly bool DockerAvailable = CheckDocker();

    [SkippableFact]
    public async Task RunsCodeAndReturnsWhatItPrinted()
    {
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run("print(6 * 7)");

        result.ExitCode.Should().Be(0);
        result.Output.Trim().Should().Be("42");
        result.TimedOut.Should().BeFalse();
    }

    [SkippableFact]
    public async Task DoesTheArithmeticTheModelGotWrong()
    {
        // The reason this capability exists. A 1.5B model asked for the days between two dates
        // answered 14; the correct answer is 24, and the sandbox gets it right because it is
        // arithmetic rather than recall.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run(
            """
            from datetime import date
            print((date(2026, 9, 14) - date(2026, 8, 21)).days)
            """);

        result.Output.Trim().Should().Be("24");
    }

    [SkippableFact]
    public async Task HasNoNetworkAccess()
    {
        // The single most important property. Without it a snippet can exfiltrate anything it was
        // given and reach every service on the host network, including the platform's own.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run(
            """
            import socket
            try:
                socket.create_connection(("1.1.1.1", 53), timeout=3)
                print("NETWORK REACHABLE")
            except Exception as error:
                print("blocked:", type(error).__name__)
            """);

        result.Output.Should().NotContain("NETWORK REACHABLE");
        result.Output.Should().Contain("blocked:");
    }

    [SkippableFact]
    public async Task CannotWriteToTheFilesystem()
    {
        // Read-only root. A snippet that can write can plant something for the next one to find.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run(
            """
            try:
                open("/evidence.txt", "w").write("x")
                print("WROTE TO DISK")
            except Exception as error:
                print("blocked:", type(error).__name__)
            """);

        result.Output.Should().NotContain("WROTE TO DISK");
        result.Output.Should().Contain("blocked:");
    }

    [SkippableFact]
    public async Task CanUseTmpForScratchWork()
    {
        // The deliberate exception. A great deal of ordinary code writes a temporary file, and
        // failing that would make the sandbox useless rather than safe. In memory, and counted
        // against the memory limit.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run(
            """
            with open("/tmp/scratch.txt", "w") as handle:
                handle.write("ok")
            print(open("/tmp/scratch.txt").read())
            """);

        result.Output.Trim().Should().Be("ok");
    }

    [SkippableFact]
    public async Task DoesNotRunAsRoot()
    {
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run("import os; print(os.getuid())");

        result.Output.Trim().Should().Be("65534");
    }

    [SkippableFact]
    public async Task IsKilledAtItsDeadline()
    {
        // Wall clock, not CPU time: a snippet that sleeps is as much of a problem as one that
        // spins, and only wall clock catches both.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run("import time; time.sleep(60); print('FINISHED')", timeoutSeconds: 5);

        result.TimedOut.Should().BeTrue();
        result.Output.Should().NotContain("FINISHED");

        // Killed near its deadline rather than allowed to run on. Generous upper bound because
        // container startup is included in the wall clock.
        result.DurationMs.Should().BeLessThan(40_000);
    }

    [SkippableFact]
    public async Task CapsRunawayOutput()
    {
        // Capped while reading, not truncated afterwards. Otherwise a snippet printing in a loop
        // fills memory in the API process - moving the denial of service from the place with
        // limits to the place without.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run(
            """
            for index in range(1000000):
                print("x" * 200)
            """,
            timeoutSeconds: 20,
            maxOutput: 5_000);

        result.Output.Length.Should().BeLessThan(6_000);
    }

    [SkippableFact]
    public async Task CannotExceedItsMemoryLimit()
    {
        // The cap has to be enforced by the kernel, not by Python politely declining. The snippet
        // asks for far more than it was given; the container is killed and the allocation never
        // completes. --memory-swap matters as much as --memory here: without it the kernel would
        // page to swap instead of killing, and the limit would be advisory.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run(
            """
            blocks = []
            for index in range(200):
                blocks.append(bytearray(8 * 1024 * 1024))
            print("ALLOCATED 1.6GB")
            """,
            timeoutSeconds: 60);

        result.Output.Should().NotContain("ALLOCATED");
        result.ExitCode.Should().NotBe(0);
    }

    [SkippableFact]
    public async Task ContainsAForkBomb()
    {
        // The case memory and CPU limits do not cover: every child is tiny, so the host runs out of
        // process slots long before the container runs out of memory. --pids-limit is the only
        // thing standing between a snippet and an unusable laptop, and it is worth proving.
        //
        // Deliberately bounded rather than a true unbounded bomb: the point is that the cap is
        // reached and refuses, which a bounded loop demonstrates just as well without betting the
        // machine on the flag being right.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run(
            """
            import os
            children = 0
            try:
                for index in range(256):
                    pid = os.fork()
                    if pid == 0:
                        os._exit(0)
                    children += 1
            except OSError as error:
                print("refused after", children, "children:", type(error).__name__)
            else:
                print("SPAWNED ALL", children)
            """,
            timeoutSeconds: 30);

        result.Output.Should().NotContain("SPAWNED ALL");
        result.Output.Should().Contain("refused after");
    }

    [SkippableFact]
    public async Task ReportsAFailingProgramRatherThanThrowing()
    {
        // A non-zero exit is a real answer. The traceback is the most useful thing to hand back:
        // it is what lets the next attempt be different rather than identical.
        Skip.IfNot(DockerAvailable, "Docker is not available.");

        var result = await Run("raise ValueError('deliberate')");

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("ValueError");
    }

    private static Task<CodeResult> Run(
        string code, int timeoutSeconds = 30, int maxOutput = 8_000)
    {
        var options = new CodeExecutionOptions
        {
            Enabled = true,
            Image = "python:3.12-alpine",
            TimeoutSeconds = timeoutSeconds,
            MemoryMb = 256,
            Cpus = 0.5,
            MaxProcesses = 64,
            MaxOutputCharacters = maxOutput
        };

        var runner = new DockerCodeRunner(
            new FixedOptionsMonitor<CodeExecutionOptions>(options),
            NullLogger<DockerCodeRunner>.Instance);

        return runner.RunAsync(code, CancellationToken.None);
    }

    private static bool CheckDocker()
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "docker", "version --format {{.Server.Version}}")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (process is null)
            {
                return false;
            }

            return process.WaitForExit(10_000) && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

internal sealed class FixedOptionsMonitor<T> : Microsoft.Extensions.Options.IOptionsMonitor<T>
{
    public FixedOptionsMonitor(T value) => CurrentValue = value;

    public T CurrentValue { get; }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
