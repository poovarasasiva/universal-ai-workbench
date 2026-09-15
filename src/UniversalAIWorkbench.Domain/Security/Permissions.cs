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

    /// <summary>
    /// Permission to make the platform reach out to the public internet.
    ///
    /// Separate from the read permissions rather than folded into one of them: "may query our
    /// systems" and "may cause our servers to talk to the internet" are different decisions, and
    /// the second one carries the deployment's network position with it.
    /// </summary>
    public const string ResearchExecute = "research.execute";

    /// <summary>
    /// May run code that a model wrote, in a sandbox.
    ///
    /// Its own permission rather than folded into research or admin, because it is its own
    /// decision. The sandbox has no network and no writable filesystem, so the residual risk is
    /// consumption and whatever a container escape would be worth - which is small but not nothing,
    /// and not something to grant by implication.
    /// </summary>
    public const string CodeExecute = "code.execute";
    /// <summary>
    /// May have the platform remember things about them between conversations.
    ///
    /// Its own permission because memory changes what a deployment is: it starts keeping statements
    /// about people between sessions. Folding it into an existing grant would mean somebody already
    /// holding that grant acquired this one without anybody deciding to give it.
    /// </summary>
    public const string MemoryWrite = "memory.write";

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
