namespace UniversalAIWorkbench.Domain.Security;

/// <summary>Permission string constants. Capabilities declare one; policies grant them to roles.</summary>
public static class Permissions
{
    public const string WorkflowExecute = "workflow.execute";
    public const string DocumentRead = "document.read";
    public const string DocumentWrite = "document.write";
    public const string IncidentRead = "incident.read";
    public const string IncidentWrite = "incident.write";
    public const string CustomerRead = "customer.read";
    public const string CustomerWrite = "customer.write";
    public const string OrderRead = "order.read";
    public const string OrderWrite = "order.write";
    public const string KnowledgeRead = "knowledge.read";
    public const string HighRiskExecute = "highrisk.execute";
    public const string AdminManage = "admin.manage";
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string Analyst = "Analyst";
    public const string Support = "Support";
    public const string User = "User";
    public const string Viewer = "Viewer";
}
