using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Memory;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Entities;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities.Business;

public sealed class RememberArguments
{
    [Required]
    [Description(
        "One short statement worth carrying into future conversations, in your own words. "
        + "A fact or a preference, not a summary of the conversation.")]
    [StringLength(500, MinimumLength = 3)]
    public string Content { get; set; } = string.Empty;

    [Description("Either 'fact' or 'preference'. Defaults to fact.")]
    [StringLength(20)]
    public string Kind { get; set; } = "fact";
}

/// <summary>
/// Remembers something about this user for future conversations.
///
/// **Why this is a capability rather than something the platform does automatically.** Automatic
/// extraction - watching a conversation and saving what looks important - is the obvious design and
/// the wrong one here. It writes statements about a person that nobody chose to write, from a model
/// that cannot tell a fact from an aside, into a store that will repeat them later as though the
/// platform knows them. Making it a tool means the model has to decide to remember, and that
/// decision is authorized, policy-checked and audited like every other thing it can do.
///
/// It writes to the **caller's own** memory. The scope is not an argument: a model that could choose
/// to write at tenant scope would have a way to put text in front of every other user, and the
/// difference between "remember that I prefer short answers" and "remember that everyone prefers
/// short answers" is not a judgement worth delegating.
///
/// Low-risk write rather than read. It changes nothing a person owns today, but it changes what they
/// are told tomorrow, and calling that a read would put it in the same class as looking up an order.
/// </summary>
public sealed class RememberCapability : Capability<RememberArguments>
{
    private readonly IMemoryStore _memories;
    private readonly IOptionsMonitor<MemoryOptions> _options;

    public RememberCapability(IMemoryStore memories, IOptionsMonitor<MemoryOptions> options)
    {
        _memories = memories;
        _options = options;
    }

    public override CapabilityDescriptor Descriptor => new()
    {
        Name = "remember",

        Description =
            "Saves one short fact or preference about the current user, so it is available in "
            + "future conversations. Use it when the user states something durable about "
            + "themselves or how they want to be helped - not to summarise what was just said.",

        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "content": {
                  "type": "string",
                  "description": "One short statement to remember."
                },
                "kind": {
                  "type": "string",
                  "enum": ["fact", "preference"],
                  "description": "What sort of thing it is."
                }
              },
              "required": ["content"]
            }
            """),

        Risk = RiskLevel.LowRiskWrite,
        RequiredPermission = Permissions.MemoryWrite,

        // Not on the MCP surface. An external client writing into a user's memory would be
        // depositing text that a later conversation reads as established, from a trust context
        // that is not the user's.
        ExposeViaMcp = false
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        RememberArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        if (!_options.CurrentValue.Enabled)
        {
            // Named plainly so the model stops trying rather than rephrasing. A vague failure
            // invites a retry; naming the setting does not.
            return Error.Validation(
                "memory.disabled", "Memory is switched off in this deployment.");
        }

        var existing = await _memories
            .ListAsync(caller, _options.CurrentValue.MaxPerUser + 1, cancellationToken)
            .ConfigureAwait(false);

        if (existing.Count >= _options.CurrentValue.MaxPerUser)
        {
            // Refused rather than silently evicting something. Choosing what to forget on somebody
            // else's behalf is a decision the platform should not make quietly.
            return Error.Validation(
                "memory.full",
                $"You already have {existing.Count} memories, which is the limit. "
                + "Remove some before adding more.");
        }

        var kind = arguments.Kind?.Trim().ToLowerInvariant() switch
        {
            "preference" => MemoryKind.Preference,
            _ => MemoryKind.Fact
        };

        var stored = await _memories
            .RememberAsync(
                caller,
                new MemoryWrite(arguments.Content, MemoryScope.User, kind),
                cancellationToken)
            .ConfigureAwait(false);

        return new CapabilityOutput(
            new { id = stored.Id, content = stored.Content, kind = stored.Kind.ToString(), stored.ExpiresAt },
            $"Remembered: {stored.Content}");
    }
}

public sealed class ForgetArguments
{
    [Required]
    [Description("The id of the memory to remove, as given when it was recalled.")]
    [StringLength(64, MinimumLength = 1)]
    public string Id { get; set; } = string.Empty;
}

/// <summary>
/// Removes one remembered thing.
///
/// Its own capability rather than a flag on remember, because forgetting is what makes remembering
/// acceptable. A system that accumulates statements about somebody with no way to remove one is not
/// a memory, it is a record - and the person it is about should be able to correct it through the
/// same conversation that created it.
/// </summary>
public sealed class ForgetCapability : Capability<ForgetArguments>
{
    private readonly IMemoryStore _memories;

    public ForgetCapability(IMemoryStore memories) => _memories = memories;

    public override CapabilityDescriptor Descriptor => new()
    {
        Name = "forget",

        Description =
            "Removes one previously remembered fact or preference, by its id. Use it when the user "
            + "says something you remembered is wrong or no longer true.",

        InputSchema = JsonSerializer.Deserialize<JsonElement>(
            """
            {
              "type": "object",
              "properties": {
                "id": { "type": "string", "description": "The memory's id." }
              },
              "required": ["id"]
            }
            """),

        Risk = RiskLevel.LowRiskWrite,
        RequiredPermission = Permissions.MemoryWrite,
        ExposeViaMcp = false
    };

    protected override async Task<Result<CapabilityOutput>> HandleAsync(
        ForgetArguments arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(arguments.Id, out var id))
        {
            return Error.Validation("forget.invalid_id", "That is not a memory id.");
        }

        var removed = await _memories.ForgetAsync(caller, id, cancellationToken).ConfigureAwait(false);

        // The same answer either way. A caller must not be able to learn that a memory exists by
        // the shape of the error they get for deleting somebody else's.
        return new CapabilityOutput(
            new { id = arguments.Id, removed },
            removed ? "Forgotten." : "There is no such memory of yours to forget.");
    }
}
