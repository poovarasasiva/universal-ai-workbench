using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Approvals;

/// <summary>
/// Decides whether a specific high-risk action has already been approved by a human.
///
/// The decisive property is that an approval is bound to the **exact arguments** that were shown
/// to the approver, by hash. Approving "cancel order ORD-1005" does not authorise "cancel order
/// ORD-1001". Without that binding, an approval degrades into a general permission slip, and a
/// model that has obtained consent for a harmless action could perform a damaging one.
///
/// It is a lookup rather than a flag on the invocation context for the same reason: a boolean the
/// caller sets can be set wrongly, and the security of the system would then rest on every call
/// site passing it correctly.
/// </summary>
public interface IApprovalGate
{
    /// <summary>
    /// Returns the approval covering this exact action, or null. Never returns an approval that is
    /// expired, rejected, still pending, or recorded against different arguments.
    /// </summary>
    Task<ApprovalGrant?> FindGrantAsync(
        Guid workflowExecutionId,
        string capabilityName,
        string argumentsHash,
        CancellationToken cancellationToken);

    /// <summary>Records a new pending approval and returns its id.</summary>
    Task<Guid> RequestAsync(
        Guid workflowExecutionId,
        CallerContext caller,
        string capabilityName,
        RiskLevel risk,
        string arguments,
        string argumentsHash,
        string rationale,
        string expectedEffect,
        int approvalsRequired,
        string? approverRole,
        PolicyTimeoutAction timeoutAction,
        CancellationToken cancellationToken);

    /// <summary>
    /// Marks an approval consumed so it cannot authorise a second execution.
    /// </summary>
    Task ConsumeAsync(Guid approvalId, CancellationToken cancellationToken);

    /// <summary>
    /// Arguments a person substituted for the model's, for this run and capability, or null.
    ///
    /// Consulted before the arguments are hashed, because the workflow re-runs from the top when an
    /// approval arrives and the model produces its original arguments again. Without this the
    /// approver's edit would be discarded and the action would run exactly as first proposed - the
    /// worst possible outcome, since the screen would have shown the edit being approved.
    /// </summary>
    Task<string?> FindEditedArgumentsAsync(
        Guid workflowExecutionId, string capabilityName, CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a pending approval's arguments and terms, discarding every vote cast so far.
    /// </summary>
    /// <remarks>
    /// Votes are discarded because an approval is consent to <em>specific</em> arguments. Carrying
    /// an approval across an edit would let a second approver change the amount after the first had
    /// agreed to it - consent for one action becoming authority for another, which is the exact
    /// substitution the argument hash exists to prevent.
    /// </remarks>
    Task<Result> ReviseAsync(
        Guid approvalId,
        string arguments,
        string argumentsHash,
        int approvalsRequired,
        string? approverRole,
        CallerContext editor,
        CancellationToken cancellationToken);
}

/// <param name="DecidedBy">
/// The human who approved. Recorded separately from the requester so the audit trail shows both
/// who asked and who permitted.
/// </param>
public sealed record ApprovalGrant(Guid ApprovalId, string DecidedBy, DateTimeOffset DecidedAt);

/// <summary>
/// Canonical hashing of capability arguments.
///
/// Canonicalisation matters: the same logical arguments must hash identically regardless of
/// property order or whitespace, or an approval would fail to match its own action for cosmetic
/// reasons. Equally, any real change to a value must change the hash, which is what makes
/// substitution detectable.
/// </summary>
public static class ArgumentsHasher
{
    public static string Hash(JsonElement arguments) => Hash(Canonicalise(arguments));

    public static string Hash(string canonicalJson)
    {
        var bytes = Encoding.UTF8.GetBytes(canonicalJson);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    /// <summary>
    /// Produces a stable JSON representation: object properties sorted by name, arrays left in
    /// order (their order is meaningful), and no insignificant whitespace.
    /// </summary>
    public static string Canonicalise(JsonElement element)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            Write(element, writer);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();

                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();

                foreach (var item in element.EnumerateArray())
                {
                    Write(item, writer);
                }

                writer.WriteEndArray();
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }
}

/// <summary>
/// Outcome of a human decision, returned to the API layer.
/// </summary>
/// <param name="Approved">
/// True only when the request is now fully granted. A recorded approval that is still waiting for
/// a second person is <c>false</c> with <c>Outstanding</c> above zero - conflating the two would
/// tell the first approver of a two-approver refund that the money had moved.
/// </param>
/// <param name="Outstanding">How many further distinct approvals are still needed.</param>
public sealed record ApprovalDecision(
    Guid ApprovalId,
    Guid WorkflowExecutionId,
    bool Approved,
    int Outstanding = 0);

/// <summary>Pending approval as presented to a human for a decision.</summary>
public sealed record PendingApproval(
    Guid ApprovalId,
    Guid WorkflowExecutionId,
    string CapabilityName,
    string Risk,
    string Arguments,
    string Rationale,
    string ExpectedEffect,
    string RequestedBy,
    DateTimeOffset RequestedAt,
    DateTimeOffset ExpiresAt,
    int ApprovalsRequired = 1,
    int ApprovalsRecorded = 0,
    string? ApproverRole = null,
    /// <summary>Who changed the arguments, when somebody did. Arguments above are then theirs.</summary>
    string? EditedBy = null,

    /// <summary>
    /// What sorts of personal data the arguments contain, if any.
    ///
    /// Named rather than redacted. An approver has to see the exact arguments - that is the whole
    /// purpose of the screen, and hiding them would make the approval meaningless - but they
    /// should know when the thing they are about to read on a shared screen contains somebody's
    /// card number.
    /// </summary>
    IReadOnlyList<string>? PersonalData = null);

public interface IApprovalService
{
    Task<IReadOnlyList<PendingApproval>> GetPendingAsync(string tenantId, CancellationToken cancellationToken);

    Task<Result<ApprovalDecision>> DecideAsync(
        Guid approvalId, bool approve, string? reason, CallerContext decider, CancellationToken cancellationToken);
}
