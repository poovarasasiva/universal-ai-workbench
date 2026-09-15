namespace UniversalAIWorkbench.Domain.Security;

/// <summary>What to do with an approval nobody answered.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum PolicyTimeoutAction
{
    /// <summary>Refuse. The default, and the only safe one for an unattended queue.</summary>
    Reject = 0,

    /// <summary>Ask somebody more senior instead.</summary>
    Escalate = 1,

    /// <summary>Abandon the run.</summary>
    Cancel = 2

    // There is deliberately no Approve. A timeout is the absence of a decision, and a policy that
    // could turn silence into consent would make an unattended queue into a rubber stamp - which is
    // exactly the failure an approval gate exists to prevent.
}
