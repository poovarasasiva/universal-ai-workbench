using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Execution;

namespace UniversalAIWorkbench.Infrastructure.Execution;

/// <summary>
/// Runs a snippet in a throwaway container.
///
/// Every argument passed to docker is fixed here or comes from configuration. The snippet itself
/// goes in on stdin and appears nowhere on a command line. That is deliberate and it is the whole
/// security story of this class: if model output could reach the argument list, a snippet could
/// rewrite the flags that are supposed to contain it - mount the host filesystem, restore the
/// network, remove the memory cap - and the sandbox would be a suggestion.
///
/// The flags, and what each one is for:
///
///   --network none      No outbound anything. A snippet cannot exfiltrate, cannot fetch, and
///                       cannot reach the platform's own services on the host.
///   --read-only         No writable filesystem, so nothing persists and nothing is planted.
///   --tmpfs /tmp        Except a small scratch area in memory, because a great deal of ordinary
///                       code writes a temporary file and failing that would make the sandbox
///                       useless rather than safe. Counted against the memory limit.
///   --memory / --cpus   Bounded consumption, so a snippet cannot starve the model runtime that
///                       shares this machine.
///   --pids-limit        The fork-bomb defence. Memory and CPU caps do not stop one: each child is
///                       tiny, so the host runs out of process slots long before the container
///                       runs out of memory.
///   --user 65534:65534  Nobody. Even inside the container, not root.
///   --cap-drop ALL      No Linux capabilities at all.
///   --security-opt no-new-privileges
///                       A setuid binary inside the image cannot raise privilege.
///   --rm                The container is gone the moment it exits.
///
/// This requires a Docker daemon the API process can talk to. In a containerised deployment that
/// means mounting the socket, which hands the container control of the host daemon - a bigger grant
/// than the feature is worth for most deployments. Off by default for that reason as much as any
/// other.
/// </summary>
public sealed class DockerCodeRunner : ISandboxedCodeRunner
{
    private readonly IOptionsMonitor<CodeExecutionOptions> _options;
    private readonly ILogger<DockerCodeRunner> _logger;

    public DockerCodeRunner(
        IOptionsMonitor<CodeExecutionOptions> options, ILogger<DockerCodeRunner> logger)
    {
        _options = options;
        _logger = logger;
    }

    public bool Enabled => _options.CurrentValue.Enabled;

    public async Task<CodeResult> RunAsync(string code, CancellationToken cancellationToken)
    {
        var options = _options.CurrentValue;
        var stopwatch = Stopwatch.StartNew();

        var start = new ProcessStartInfo("docker")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var argument in new[]
                 {
                     "run", "--rm", "--interactive",
                     "--network", "none",
                     "--read-only",
                     "--tmpfs", "/tmp:rw,noexec,nosuid,size=16m",
                     "--memory", $"{options.MemoryMb}m",

                     // Without this the memory cap is half a cap: the kernel would page to swap
                     // instead of killing, and a snippet could use far more than it was given.
                     "--memory-swap", $"{options.MemoryMb}m",
                     "--cpus", options.Cpus.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture),
                     "--pids-limit", options.MaxProcesses.ToString(System.Globalization.CultureInfo.InvariantCulture),
                     "--user", "65534:65534",
                     "--cap-drop", "ALL",
                     "--security-opt", "no-new-privileges",
                     options.Image,

                     // Reads the program from stdin. The snippet is never an argument.
                     "python", "-"
                 })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = start };

        // The deadline is ours, not the container's. A container told to stop can ignore it; a
        // process we kill cannot.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));

        var output = new StringBuilder();
        var timedOut = false;

        try
        {
            process.Start();

            // Written and closed before reading. Python waits for end-of-input before it runs
            // anything, so leaving the pipe open would deadlock: we would be waiting for output
            // that cannot start until we stop writing.
            await process.StandardInput.WriteAsync(code).ConfigureAwait(false);
            process.StandardInput.Close();

            var readOut = ReadAsync(process.StandardOutput, output, options.MaxOutputCharacters, deadline.Token);
            var readErr = ReadAsync(process.StandardError, output, options.MaxOutputCharacters, deadline.Token);

            await Task.WhenAll(readOut, readErr).ConfigureAwait(false);
            await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            timedOut = !cancellationToken.IsCancellationRequested;

            TryKill(process);

            if (!timedOut)
            {
                throw;
            }
        }
        catch (Exception ex)
        {
            // Docker missing, daemon down, image not pulled. Reported as a failed execution rather
            // than thrown: the caller is a capability, and a tool that throws where it could return
            // a message turns an operational problem into an unhandled fault.
            _logger.LogWarning(ex, "The code sandbox could not be started.");

            return new CodeResult(
                $"The sandbox could not be started: {ex.Message}", ExitCode: -1, TimedOut: false,
                stopwatch.ElapsedMilliseconds);
        }

        stopwatch.Stop();

        return new CodeResult(
            output.ToString(),
            timedOut ? -1 : process.ExitCode,
            timedOut,
            stopwatch.ElapsedMilliseconds);
    }

    /// <summary>
    /// Reads a stream up to the cap, then stops reading.
    ///
    /// Capped here rather than truncated afterwards: a snippet printing in a loop would otherwise
    /// fill memory in this process, moving the denial of service from the place with limits to the
    /// place without.
    /// </summary>
    private static async Task ReadAsync(
        StreamReader reader, StringBuilder sink, int cap, CancellationToken cancellationToken)
    {
        var buffer = new char[4096];

        while (!cancellationToken.IsCancellationRequested)
        {
            var read = await reader.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

            if (read == 0)
            {
                return;
            }

            lock (sink)
            {
                if (sink.Length >= cap)
                {
                    return;
                }

                var room = Math.Min(read, cap - sink.Length);
                sink.Append(buffer, 0, room);

                if (sink.Length >= cap)
                {
                    sink.Append("\n… [output truncated]");
                    return;
                }
            }
        }
    }

    private void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                // The whole tree: docker run spawns a client that owns the container, and killing
                // only the parent would leave the container running with nobody watching it.
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not kill a sandbox that exceeded its deadline.");
        }
    }
}
