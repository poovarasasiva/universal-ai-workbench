namespace UniversalAIWorkbench.Domain.Entities;

/// <summary>
/// A record that one capability already ran, with these exact arguments, inside this run.
///
/// Exists because recovery is re-execution. A run whose process died is reclaimed and started
/// again from the top - which is safe for a read, and is the difference between cancelling an
/// order once and cancelling it twice for anything that writes.
///
/// The approval gate already covers the high-risk case: an approval is consumed after the effect,
/// so a second attempt finds no grant. That protects exactly the capabilities that pause for a
/// human, and nothing else. A LowRiskWrite - recording an incident, say - needs no approval and
/// would simply happen again.
///
/// So the key is the run, the capability and the arguments. Not a caller-supplied idempotency key:
/// the caller here is a model, and asking it to invent and reuse a key correctly across a crash is
/// asking the untrusted component to implement the safety property.
/// </summary>
public sealed class CapabilityExecution
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string TenantId { get; set; }

    /// <summary>The run this happened in. Idempotency is scoped to one run, deliberately.</summary>
    public required Guid WorkflowExecutionId { get; set; }

    public required string CapabilityName { get; set; }

    /// <summary>
    /// Hash of the canonical arguments.
    ///
    /// The same capability called twice with different arguments is two different actions and both
    /// should happen. Cancelling ORD-1001 and cancelling ORD-1002 are not a retry.
    /// </summary>
    public required string ArgumentsHash { get; set; }

    /// <summary>
    /// What it returned the first time, replayed to the model on a repeat.
    ///
    /// Replayed rather than re-derived: the model asked a question and got an answer, and a
    /// resumed run should see the same answer rather than a note saying it already asked.
    /// </summary>
    public string? Result { get; set; }

    public DateTimeOffset ExecutedAt { get; set; } = DateTimeOffset.UtcNow;
}
