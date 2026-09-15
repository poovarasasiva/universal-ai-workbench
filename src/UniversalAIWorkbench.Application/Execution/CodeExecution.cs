using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Execution;

/// <param name="Output">Combined stdout and stderr, truncated to the configured cap.</param>
/// <param name="ExitCode">Zero on success. Non-zero is a legitimate result, not a platform fault.</param>
/// <param name="TimedOut">True when the sandbox was killed at its deadline.</param>
/// <param name="DurationMs">Wall-clock time including container start.</param>
public sealed record CodeResult(string Output, int ExitCode, bool TimedOut, long DurationMs);

/// <summary>
/// Runs a snippet somewhere it cannot do harm.
///
/// The rule this exists to honour: model-generated code is never executed inside the application
/// process. Not in a restricted AppDomain, not behind a parser, not "only arithmetic" - in a
/// separate container with no network, no writable filesystem, bounded memory, bounded CPU and a
/// deadline. Anything less is a sandbox in name.
///
/// The code travels on stdin and never on a command line. Everything the runner passes as an
/// argument is fixed by configuration, so there is no path by which model output becomes part of
/// the command that starts the sandbox. That is the difference between running untrusted code and
/// being injected by it.
/// </summary>
public interface ISandboxedCodeRunner
{
    /// <summary>True when the platform is configured and able to run code at all.</summary>
    bool Enabled { get; }

    Task<CodeResult> RunAsync(string code, CancellationToken cancellationToken);
}

/// <summary>
/// The sandbox, and every limit on it.
///
/// Off by default. A deployment that has not thought about this should not be running code that a
/// model wrote, and a default of "on" would mean the decision was made by whoever did not change
/// a setting.
/// </summary>
public sealed class CodeExecutionOptions
{
    public const string SectionName = "CodeExecution";

    public bool Enabled { get; set; }

    /// <summary>
    /// The image. Pinned by tag in configuration rather than built here, so an operator can see
    /// and choose exactly what their untrusted code runs inside.
    /// </summary>
    [Required] public string Image { get; set; } = "python:3.12-alpine";

    /// <summary>
    /// Wall clock, not CPU time. A snippet that sleeps is as much of a problem as one that spins,
    /// and only wall clock catches both.
    /// </summary>
    [Range(1, 120)] public int TimeoutSeconds { get; set; } = 10;

    [Range(16, 2048)] public int MemoryMb { get; set; } = 256;

    /// <summary>CPU share. Below one so a snippet cannot take a whole core from the model runtime.</summary>
    [Range(0.1, 4.0)] public double Cpus { get; set; } = 0.5;

    /// <summary>
    /// Process cap inside the sandbox.
    ///
    /// The defence against a fork bomb, which memory and CPU limits do not stop - each child is
    /// small and the limits are per container, so without this the host runs out of process slots
    /// before the container runs out of memory.
    /// </summary>
    [Range(1, 512)] public int MaxProcesses { get; set; } = 64;

    /// <summary>
    /// Cap on captured output.
    ///
    /// A snippet printing in a loop would otherwise fill memory here rather than in the sandbox -
    /// moving the denial of service from the place with limits to the place without.
    /// </summary>
    [Range(256, 1_000_000)] public int MaxOutputCharacters { get; set; } = 8_000;

    /// <summary>
    /// Longest snippet accepted.
    ///
    /// Bounded before the sandbox starts, because rejecting a megabyte of code costs nothing and
    /// starting a container to reject it costs a container.
    /// </summary>
    [Range(1, 100_000)] public int MaxCodeCharacters { get; set; } = 8_000;
}
