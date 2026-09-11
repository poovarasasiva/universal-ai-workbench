namespace UniversalAIWorkbench.Domain.Security;

/// <summary>
/// Risk classification of a capability. Assigned by the application at registration time -
/// never inferred by, or negotiable with, the model.
/// </summary>
public enum RiskLevel
{
    /// <summary>Side-effect free retrieval.</summary>
    Read = 0,

    /// <summary>Reversible, low-impact writes (a comment, a draft).</summary>
    LowRiskWrite = 1,

    /// <summary>Writes with real business impact (updating an order, sending a notification).</summary>
    HighRiskWrite = 2,

    /// <summary>Destructive or financially significant actions.</summary>
    Critical = 3
}

public static class RiskLevelExtensions
{
    public static bool IsWrite(this RiskLevel level) => level > RiskLevel.Read;
}
