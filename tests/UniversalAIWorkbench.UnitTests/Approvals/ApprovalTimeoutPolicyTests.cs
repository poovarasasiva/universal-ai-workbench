using FluentAssertions;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Domain.Security;
using Xunit;

namespace UniversalAIWorkbench.UnitTests.Approvals;

/// <summary>
/// What happens to an approval nobody answered.
///
/// The property under all of these: no path approves. A timeout is the absence of a decision, and
/// a system that read silence as consent would make an unattended queue into a rubber stamp - the
/// exact failure the gate exists to prevent.
/// </summary>
public class ApprovalTimeoutPolicyTests
{
    [Fact]
    public void NoTimeoutActionEverApproves()
    {
        // Exhaustive over the enum rather than over a list someone maintains: a value added later
        // is covered by this test the day it is added, which is the day it would otherwise slip
        // through as an unhandled case.
        foreach (var action in Enum.GetValues<PolicyTimeoutAction>())
        {
            foreach (var escalated in new[] { true, false })
            {
                var outcome = ApprovalTimeoutPolicy.Decide(action, escalated);

                outcome.Should().BeOneOf(
                    ApprovalTimeoutOutcome.Reject,
                    ApprovalTimeoutOutcome.Cancel,
                    ApprovalTimeoutOutcome.Escalate);
            }
        }
    }

    [Fact]
    public void EscalationHappensOnceAndThenRefuses()
    {
        // The second expiry is the one that matters. An approval that re-escalated every time
        // would keep extending its own deadline, which is indistinguishable from having none, and
        // the action would stay approvable indefinitely instead of being refused.
        ApprovalTimeoutPolicy.Decide(PolicyTimeoutAction.Escalate, alreadyEscalated: false)
            .Should().Be(ApprovalTimeoutOutcome.Escalate);

        ApprovalTimeoutPolicy.Decide(PolicyTimeoutAction.Escalate, alreadyEscalated: true)
            .Should().Be(ApprovalTimeoutOutcome.Reject);
    }

    [Theory]
    [InlineData(PolicyTimeoutAction.Reject, ApprovalTimeoutOutcome.Reject)]
    [InlineData(PolicyTimeoutAction.Cancel, ApprovalTimeoutOutcome.Cancel)]
    public void TheChosenActionIsTheActionTaken(
        PolicyTimeoutAction action, ApprovalTimeoutOutcome expected)
    {
        // Reject and Cancel are recorded differently - Approver versus Timeout as the run's stop
        // reason - so they have to stay distinguishable here.
        ApprovalTimeoutPolicy.Decide(action, alreadyEscalated: false).Should().Be(expected);
        ApprovalTimeoutPolicy.Decide(action, alreadyEscalated: true).Should().Be(expected);
    }

    [Fact]
    public void AnUnrecognisedActionRefuses()
    {
        // A value from a future version, or a corrupt row. The unhandled case must stop an action,
        // never allow one: falling through to "approve" is the one outcome that could do harm.
        ApprovalTimeoutPolicy.Decide((PolicyTimeoutAction)99, alreadyEscalated: false)
            .Should().Be(ApprovalTimeoutOutcome.Reject);
    }
}
