using System.ComponentModel.DataAnnotations;

namespace UniversalAIWorkbench.Application.Configuration;

/// <summary>
/// Hard execution limits. These are enforced by deterministic code, never by prompt instructions,
/// and exist to make unbounded agent loops and unbounded consumption structurally impossible.
/// </summary>
public sealed class WorkflowOptions
{
    public const string SectionName = "Workflow";

    [Range(1, 100)] public int MaxSteps { get; set; } = 20;
    [Range(1, 100)] public int MaxToolCalls { get; set; } = 25;
    [Range(1, 50)] public int MaxAgentTurns { get; set; } = 12;
    [Range(1, 32)] public int MaxParallelOperations { get; set; } = 4;
    [Range(1, 3600)] public int TimeoutSeconds { get; set; } = 300;

    /// <summary>Cap on a single tool result before truncation, to bound prompt growth.</summary>
    [Range(256, 1_000_000)] public int MaxToolResultBytes { get; set; } = 32_768;

    [Range(256, 1_000_000)] public int MaxOutputBytes { get; set; } = 131_072;
}

public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    public bool RequireApprovalForHighRisk { get; set; } = true;
    public bool RequireApprovalForCritical { get; set; } = true;

    [Range(1024, 100_000_000)] public long MaxRequestBytes { get; set; } = 10_485_760;
    [Range(1, 100_000)] public int MaxPromptCharacters { get; set; } = 32_000;

    /// <summary>Empty means "all registered capabilities"; otherwise an explicit allow-list.</summary>
    public IList<string> AllowedCapabilities { get; set; } = [];

    /// <summary>Hosts the research/fetch tools may contact. Empty blocks outbound fetching entirely (SSRF defence).</summary>
    public IList<string> AllowedOutboundHosts { get; set; } = [];
}

public sealed class RagOptions
{
    public const string SectionName = "Rag";

    [Range(1, 100)] public int TopK { get; set; } = 5;
    [Range(1, 500)] public int CandidateCount { get; set; } = 30;
    [Range(0.0, 1.0)] public double ScoreThreshold { get; set; } = 0.35;
    [Range(128, 8192)] public int ChunkSize { get; set; } = 1000;
    [Range(0, 2048)] public int ChunkOverlap { get; set; } = 150;
    public bool HybridSearchEnabled { get; set; } = true;
    public bool RerankingEnabled { get; set; } = true;
    [Range(256, 200_000)] public int MaxContextCharacters { get; set; } = 12_000;
}

/// <summary>
/// Simple configuration-driven feature flags. Deliberately not a feature-flag platform.
/// </summary>
public sealed class FeatureOptions
{
    public const string SectionName = "Features";

    public bool Rag { get; set; } = true;
    public bool Mcp { get; set; } = true;
    public bool DeepResearch { get; set; }
    public bool DocumentIntelligence { get; set; }
    public bool Memory { get; set; } = true;
    public bool HumanInTheLoop { get; set; } = true;
    public bool Evaluation { get; set; }
    public bool Multimodal { get; set; }
}

/// <summary>
/// External MCP servers this deployment may connect to.
///
/// There is no discovery mechanism by design. Every server and every tool is named explicitly in
/// configuration, so the set of external code paths reachable from an agent is something an
/// operator decided, not something a remote party can expand.
/// </summary>
public sealed class McpOptions
{
    public const string SectionName = "Mcp";

    /// <summary>Master switch for outbound MCP. Off means no external connection is attempted.</summary>
    public bool Enabled { get; set; }

    public IList<McpServerOptions> Servers { get; set; } = [];
}

public sealed class McpServerOptions
{
    [Required]
    public required string Name { get; set; }

    [Required]
    public required Uri Endpoint { get; set; }

    /// <summary>
    /// Tools admitted from this server. Empty means none: a server that has not had its tools
    /// reviewed contributes nothing, rather than everything it happens to advertise.
    /// </summary>
    public IList<string> AllowedTools { get; set; } = [];

    [Range(1, 300)]
    public int TimeoutSeconds { get; set; } = 30;
}
