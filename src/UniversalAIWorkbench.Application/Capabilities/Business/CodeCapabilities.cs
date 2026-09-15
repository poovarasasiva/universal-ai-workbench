using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Execution;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

public sealed class RunCodeArguments
{
    [Required]
    [Description(
        "A complete, self-contained Python program. It runs with no network access and no "
        + "writable filesystem except /tmp, and must print its result to standard output.")]
    [StringLength(8_000, MinimumLength = 1)]
    public string Code { get; set; } = string.Empty;
}

/// <summary>
/// Runs a short Python program in a sandbox.
///
/// The case for it: some questions are arithmetic or data shaping, and a language model is a poor
/// calculator. This platform already learned that once - get_order_status computes elapsed days in
/// C# because a 1.5B model given three timestamps produced a paragraph of correct facts with no
/// number in it. Computed fields solve that where the question is known in advance. This is the
/// same answer where it is not.
///
/// The case against, and why it is off by default: it is the only capability that runs something
/// the model wrote rather than something a person wrote. Every other capability is a fixed piece of
/// C# the model may ask for by name; this one is an escape hatch from that property, and the
/// sandbox is the only thing keeping it honest.
///
/// So it is off at three levels, and all three must be undone deliberately:
///   CodeExecution:Enabled must be true,
///   the caller must hold code.execute, which only Admin has,
///   and a Docker daemon must be reachable.
///
/// Never exposed over MCP. An external client is a different trust context, and the one capability
/// that executes code is the last one to hand to it.
/// </summary>
public sealed class RunCodeCapability : Capability<RunCodeArguments>
{
    private readonly ISandboxedCodeRunner _runner;
    private readonly IOptionsMonitor<CodeExecutionOptions> _options;

    public RunCodeCapability(
        ISandboxedCodeRunner runner, IOptionsMonitor<CodeExecutionOptions> options)
    {
        _runner = runner;
        _options = options;
    }

    public override CapabilityDescriptor Descriptor => new()
    {
        Name = "run_code",

        Description =
            "Runs a short Python program in an isolated sandbox and returns what it printed. "
            + "Use for arithmetic, date maths, and reshaping data you already have. "
            + "It has NO network access and cannot read files, so it cannot fetch anything or "
            + "look anything up - pass any data it needs inside the program itself.",

        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "code": {
                  "type": "string",
                  "description": "A complete Python program that prints its result."
                }
              },
              "required": ["code"]
            }
            """),

        // A write rather than a read. It changes nothing the platform owns, but it consumes real
        // resources and executes something nobody reviewed, and calling that a read would put it
        // in the same class as looking up an order.
        Risk = RiskLevel.LowRiskWrite,
        RequiredPermission = Permissions.CodeExecute,

        // Never. An external MCP client is a different trust context from a signed-in user, and
        // this is the capability that runs code.
        ExposeViaMcp = false,

        Timeout = TimeSpan.FromSeconds(60)
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        RunCodeArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        if (!_runner.Enabled)
        {
            // Told plainly, so the model stops trying rather than rephrasing. A vague failure
            // invites a retry; naming the setting does not.
            return Error.Validation(
                "code.disabled",
                "Code execution is switched off in this deployment.");
        }

        var options = _options.CurrentValue;

        if (arguments.Code.Length > options.MaxCodeCharacters)
        {
            // Refused before a container starts. Rejecting oversized code costs nothing; starting
            // a sandbox to reject it costs a sandbox.
            return Error.Validation(
                "code.too_long",
                $"The program is {arguments.Code.Length} characters and the limit is {options.MaxCodeCharacters}.");
        }

        var result = await _runner.RunAsync(arguments.Code, cancellationToken).ConfigureAwait(false);

        if (result.TimedOut)
        {
            return Error.Timeout(
                "code.timeout",
                $"The program did not finish within {options.TimeoutSeconds} seconds and was stopped.");
        }

        // A non-zero exit is a real answer, not a platform failure. The model wrote code that
        // raised, and the traceback is the most useful thing to hand back - it is what lets the
        // next attempt be different rather than identical.
        var summary = result.ExitCode == 0
            ? Truncate(result.Output)
            : $"The program exited with code {result.ExitCode}.\n{Truncate(result.Output)}";

        return new CapabilityOutput(
            new
            {
                output = result.Output,
                exitCode = result.ExitCode,
                durationMs = result.DurationMs
            },
            summary);
    }

    private static string Truncate(string value) =>
        string.IsNullOrWhiteSpace(value) ? "The program printed nothing."
        : value.Length <= 500 ? value
        : value[..500] + "…";
}
