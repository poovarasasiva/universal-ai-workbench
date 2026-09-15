using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Approvals;

/// <summary>What to do with an approval whose deadline has passed.</summary>
public enum ApprovalTimeoutOutcome
{
    /// <summary>Refuse the action. The run ends, having changed nothing.</summary>
    Reject = 0,

    /// <summary>Abandon the run. Recorded differently from a refusal.</summary>
    Cancel = 1,

    /// <summary>Raise the approver requirement and give it one further window.</summary>
    Escalate = 2
}

/// <summary>
/// The decision an expired approval leads to, as a pure function.
///
/// Extracted from the background service so it can be tested at all. The service itself needs a
/// database, a clock and a hosted lifetime; this is the part that actually decides, and it is the
/// part where being wrong matters - one of these values approving would turn every unattended queue
/// into a rubber stamp.
/// </summary>
public static class ApprovalTimeoutPolicy
{
    /// <summary>
    /// Maps the rule's chosen action to what happens now.
    /// </summary>
    /// <param name="alreadyEscalated">
    /// Whether this approval has been escalated before. An approval that re-escalated on every
    /// expiry would extend its own deadline forever, which is the same as having no deadline, so
    /// the second expiry of an escalated request refuses it.
    /// </param>
    public static ApprovalTimeoutOutcome Decide(PolicyTimeoutAction action, bool alreadyEscalated) =>
        action switch
        {
            PolicyTimeoutAction.Escalate when !alreadyEscalated => ApprovalTimeoutOutcome.Escalate,

            // An escalated request that expires again is refused, not escalated a second time.
            PolicyTimeoutAction.Escalate => ApprovalTimeoutOutcome.Reject,

            PolicyTimeoutAction.Cancel => ApprovalTimeoutOutcome.Cancel,

            // Reject, and also anything unrecognised. A timeout action this code does not know
            // must fall to the strictest outcome rather than the most permissive: the failure of a
            // future value to be handled here should stop an action, never allow one.
            _ => ApprovalTimeoutOutcome.Reject
        };
}
