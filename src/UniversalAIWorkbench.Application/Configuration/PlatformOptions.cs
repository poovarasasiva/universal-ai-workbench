using System.ComponentModel.DataAnnotations;
using UniversalAIWorkbench.Domain.Security;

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

    /// <summary>
    /// How many times a run may be started before it is left alone.
    ///
    /// Bounded because a run that kills the process picking it up would otherwise be retried
    /// forever by every instance in turn - a crash loop that looks like an outage rather than one
    /// bad row.
    /// </summary>
    [Range(1, 10)] public int MaxAttempts { get; set; } = 3;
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

/// <summary>
/// Deep research limits.
///
/// Research is the most expensive thing the platform does - every source is a fetch plus a model
/// call - and it is the only workflow whose cost is driven by content the platform did not write.
/// A page that suggests five more pages worth reading is a page that can make the run grow, so the
/// bounds are on counts and bytes rather than on the model being sensible about it.
/// </summary>
public sealed class ResearchOptions
{
    public const string SectionName = "Research";

    /// <summary>"none" (default), "searxng", or "brave". Adapters are selected by this name alone.</summary>
    public string Provider { get; set; } = "none";

    /// <summary>Base address of a self-hosted SearxNG, when that provider is selected.</summary>
    public string? SearxNgEndpoint { get; set; }

    /// <summary>Read from configuration, never logged. Empty for the local SearxNG path.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Sub-questions the planner may produce. Each one costs a search and its fetches.</summary>
    [Range(1, 10)] public int MaxSubQueries { get; set; } = 4;

    [Range(1, 20)] public int MaxResultsPerQuery { get; set; } = 5;

    /// <summary>Total pages fetched across the whole run, regardless of how many were found.</summary>
    [Range(1, 50)] public int MaxSourcesFetched { get; set; } = 8;

    /// <summary>Concurrent outbound fetches. Politeness as much as resource control.</summary>
    [Range(1, 16)] public int MaxParallelFetches { get; set; } = 3;

    /// <summary>Response body cap. Enforced while reading, not from the Content-Length header.</summary>
    [Range(1024, 50_000_000)] public long MaxPageBytes { get; set; } = 2_000_000;

    /// <summary>Extracted text kept per page, after tags are stripped.</summary>
    [Range(256, 500_000)] public int MaxPageCharacters { get; set; } = 20_000;

    [Range(1, 300)] public int FetchTimeoutSeconds { get; set; } = 20;

    /// <summary>Redirect hops followed. Each hop is re-validated against the outbound policy.</summary>
    [Range(0, 10)] public int MaxRedirects { get; set; } = 3;
}

/// <summary>
/// Token budgets, which bound what a tenant can consume rather than how often it can ask.
///
/// The rate limiter already bounds request frequency, and that is not the same control: a caller
/// making a few enormous requests consumes far more model capacity than one making many small
/// ones, while staying inside every request limit. On a metered provider that is the difference
/// between a bounded bill and an unbounded one.
/// </summary>
public sealed class QuotaOptions
{
    public const string SectionName = "Quotas";

    /// <summary>
    /// Tokens one tenant may consume per UTC day. Zero or less disables quotas entirely, which is
    /// the default - a limit guessed without knowing the deployment would refuse legitimate work.
    /// </summary>
    [Range(0, long.MaxValue)]
    public long DailyTokensPerTenant { get; set; }

    /// <summary>
    /// Money one tenant may spend per UTC day, in the pricing currency. Zero disables it.
    ///
    /// Separate from the token allowance rather than derived from it: the two stop tracking each
    /// other the moment more than one model is in use, and it is the money somebody is accountable
    /// for. A deployment on local models spends zero and is bounded by tokens alone.
    /// </summary>
    [Range(0, 1_000_000)]
    public decimal DailyCostPerTenant { get; set; }

    /// <summary>
    /// Money one person may spend per UTC day. Zero disables it.
    ///
    /// Applies to people only. Background work has no user and is bounded by the tenant's
    /// allowance - charging it to whoever last touched the flow would be worse than charging it to
    /// nobody.
    /// </summary>
    [Range(0, 1_000_000)]
    public decimal DailyCostPerUser { get; set; }
}

public sealed class RagOptions
{
    public const string SectionName = "Rag";

    /// <summary>
    /// Which vector store backs retrieval. Read at registration only.
    ///
    /// Here rather than in the Azure section because it is a choice about retrieval, and an
    /// operator deciding it should be reading it next to TopK and the score threshold rather than
    /// next to a set of endpoints.
    /// </summary>
    public VectorStoreProvider VectorStore { get; set; } = VectorStoreProvider.Qdrant;

    [Range(1, 100)] public int TopK { get; set; } = 5;
    [Range(1, 500)] public int CandidateCount { get; set; } = 30;
    [Range(0.0, 1.0)] public double ScoreThreshold { get; set; } = 0.35;
    [Range(128, 8192)] public int ChunkSize { get; set; } = 1000;
    [Range(0, 2048)] public int ChunkOverlap { get; set; } = 150;
    /// <summary>
    /// Fuses a lexical ranking with the dense ranking (reciprocal-rank fusion) before the
    /// threshold is applied. There was also a RerankingEnabled flag here, read by no code and so
    /// removed: fusion is the only re-ranking this platform performs, and this flag governs it.
    /// </summary>
    public bool HybridSearchEnabled { get; set; } = true;
    [Range(256, 200_000)] public int MaxContextCharacters { get; set; } = 12_000;
}

/// <summary>
/// Goal decomposition and replanning.
///
/// Bounded on every axis that a model could otherwise run away with. A planner that can replan
/// without limit is an agent that never finishes, and "it is still thinking" is indistinguishable
/// from "it is stuck" from outside.
/// </summary>
public sealed class PlanningOptions
{
    public const string SectionName = "Planning";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Steps one plan may contain. Small on purpose: a long plan from a small model is usually a
    /// list of restatements rather than a decomposition, and each step costs a model round trip.
    /// </summary>
    [Range(1, 20)] public int MaxSteps { get; set; } = 6;

    /// <summary>
    /// How many times a plan may be revised after a step fails.
    ///
    /// Replanning is the difference between an agent and a script, and it is also the fastest way
    /// to burn a token budget in a loop: the model fails, replans something similar, fails again.
    /// Two attempts is enough to route around a genuinely unlucky step and not enough to grind.
    /// </summary>
    [Range(0, 5)] public int MaxReplans { get; set; } = 2;

    /// <summary>
    /// Steps that may run at once. Parallelism is why a plan is a graph, but each step holds a
    /// model conversation and a local runtime serving several slows all of them.
    /// </summary>
    [Range(1, 8)] public int MaxParallelSteps { get; set; } = 2;
}

/// <summary>
/// Human-in-the-loop policy.
/// </summary>
/// <summary>
/// Where to tell people the platform is waiting on them.
/// </summary>
public sealed class NotificationOptions
{
    public const string SectionName = "Notifications";

    /// <summary>
    /// An incoming webhook URL, or empty to log only.
    ///
    /// Administrator configuration, never a runtime value. A destination that a request or a model
    /// could influence would turn this into a way to aim the platform's outbound calls, and the
    /// care taken to keep payloads out of the message would stop mattering the moment the
    /// destination belonged to somebody else.
    ///
    /// Empty by default, because the platform has to work with no hosted services at all - and in
    /// that deployment the log is the channel.
    /// </summary>
    public string WebhookUrl { get; set; } = string.Empty;
}

public sealed class ApprovalOptions
{
    public const string SectionName = "Approvals";

    /// <summary>
    /// Whether the person who requested a high-risk action may also approve it.
    ///
    /// Off by default, which is separation of duty: the approval gate exists so that a second
    /// person sees the exact arguments before anything irreversible happens, and one person doing
    /// both halves is the gate approving itself.
    ///
    /// Configurable rather than absolute because a small deployment may genuinely have one
    /// administrator, and a control nobody can satisfy gets worked around - usually by sharing an
    /// account, which is worse than the thing it was avoiding. Turning it on is a deliberate,
    /// visible choice rather than a silent default.
    /// </summary>
    public bool AllowSelfApproval { get; set; }

    /// <summary>
    /// How long an approval request stays decidable.
    ///
    /// A day by default: long enough to survive a weekend request landing on a Friday evening,
    /// short enough that a stale request is not still actionable after the situation that
    /// justified it has changed. What happens at the deadline is the policy rule's
    /// <c>TimeoutAction</c>, and none of its values approve.
    ///
    /// Configurable mainly so the timeout path can be exercised: a behaviour that can only be
    /// observed by waiting a day would never actually be tested, and an untested path that ends
    /// runs is one worth being able to run deliberately.
    /// </summary>
    /// <remarks>
    /// In minutes rather than hours so the timeout path can actually be exercised. An hour is the
    /// smallest useful production value and the largest tolerable test one, which means an
    /// hours-only setting would have left this behaviour permanently unverified.
    /// </remarks>
    public int ExpiryMinutes { get; set; } = 24 * 60;

    /// <summary>
    /// How long a run waits for an answer to a question it asked.
    ///
    /// Named separately from the approval expiry rather than sharing it, because the two are
    /// answered by different people for different reasons - an approval waits on whoever is on
    /// duty, a question waits on the one person who made the request. A deployment may reasonably
    /// want a question to give up sooner.
    ///
    /// It matters most for work nobody is watching. A scheduled run executes as a service identity
    /// that no person can sign in as, and only the requester may answer a question - so a schedule
    /// whose agent asks something produces a run that cannot be answered at all. Without a deadline
    /// it would sit in the run list for ever.
    /// </summary>
    public int QuestionExpiryMinutes { get; set; } = 24 * 60;
}

/// <summary>
/// Execution tracing: what each step was given and what it returned.
///
/// Off by default, and that default is the important part. A trace holds arguments and results,
/// which is exactly what the audit trail deliberately refuses to store - so switching this on is a
/// decision to keep customer data in a second place, and it should be made deliberately rather
/// than inherited.
/// </summary>
public sealed class TraceOptions
{
    public const string SectionName = "Trace";

    public bool Enabled { get; set; }

    /// <summary>
    /// How long a trace row lives. Stamped on each row when written, so shortening this later does
    /// not retroactively extend rows already stored, and lengthening it does not resurrect the
    /// retention promise made when the data was collected.
    /// </summary>
    [Range(1, 365)] public int RetentionDays { get; set; } = 7;

    /// <summary>
    /// Cap on a stored input or output. A tool that returns a large document should leave a trace
    /// saying so, not a copy of the document.
    /// </summary>
    [Range(256, 1_000_000)] public int MaxPayloadCharacters { get; set; } = 8_000;
}

/// <summary>
/// Server-side chat threads.
///
/// History is bounded in characters rather than tokens because the platform has no tokenizer, and
/// the input guardrail it has to stay under counts characters too. One unit, measured the same way
/// in both places, beats an estimate that disagrees with the check it exists to satisfy.
/// </summary>
public sealed class ConversationOptions
{
    public const string SectionName = "Conversations";

    /// <summary>When false, threads are not stored and history must come from the caller.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Budget for replayed history, excluding the new message.</summary>
    [Range(0, 200_000)] public int MaxHistoryCharacters { get; set; } = 8_000;

    /// <summary>Hard cap on replayed turns, whatever the character budget allows.</summary>
    [Range(0, 200)] public int MaxTurns { get; set; } = 20;

    /// <summary>Threads returned by a list request.</summary>
    [Range(1, 200)] public int ListPageSize { get; set; } = 50;
}

/// <summary>
/// Simple configuration-driven feature flags. Deliberately not a feature-flag platform.
/// </summary>
public sealed class FeatureOptions
{
    public const string SectionName = "Features";

    // Only flags that something actually reads belong here. Six others once sat alongside these -
    // DeepResearch, DocumentIntelligence, Memory, HumanInTheLoop, Evaluation and Multimodal - and
    // every one of them was read by no code. A toggle that changes nothing is worse than a missing
    // toggle: an operator turning off HumanInTheLoop would reasonably believe approvals had
    // stopped. Approval behaviour is controlled by Security:RequireApprovalFor*, which is real.
    public bool Rag { get; set; } = true;
    public bool Mcp { get; set; } = true;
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
    /// Tools admitted from this server, and what each one is allowed to be.
    ///
    /// Empty means none. A server that has not had its tools reviewed contributes nothing, rather
    /// than everything it happens to advertise - the alternative default hands surface control to
    /// the remote party, who can widen it after approval simply by listing more tools.
    /// </summary>
    public IList<McpToolOptions> Tools { get; set; } = [];

    /// <summary>
    /// A bearer token or API key sent on every request to this server.
    ///
    /// Empty means the server is called anonymously, which is right for a local one and wrong for
    /// anything else. Never committed: this comes from an environment variable or a secret store,
    /// like every other credential here.
    /// </summary>
    public string? ApiKey { get; set; }

    /// <summary>
    /// The header the key goes in. Authorization by default, as a bearer token.
    ///
    /// Configurable because a good many servers use X-API-Key instead, and the alternative is a
    /// deployment that cannot talk to them at all.
    /// </summary>
    public string ApiKeyHeader { get; set; } = "Authorization";

    /// <summary>
    /// OAuth client credentials, for a server that requires them.
    ///
    /// Client credentials only - no authorization-code flow, no browser redirect. This platform
    /// connects to MCP servers from a background process with no person present, and a flow that
    /// needs someone to click "allow" cannot complete there. A deployment needing a user-delegated
    /// token should mint it elsewhere and supply it as an ApiKey.
    /// </summary>
    public McpOAuthOptions? OAuth { get; set; }

    [Range(1, 300)]
    public int TimeoutSeconds { get; set; } = 30;
}

/// <summary>
/// OAuth client credentials for one external MCP server.
/// </summary>
public sealed class McpOAuthOptions
{
    public string? ClientId { get; set; }

    /// <summary>Never committed. Supplied by environment variable or secret store.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>Scopes to request. Empty asks for whatever the server grants by default.</summary>
    public IList<string> Scopes { get; set; } = [];

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrWhiteSpace(ClientSecret);
}

/// <summary>
/// One admitted external tool, and the terms it is admitted on.
///
/// The defaults are the important part. An external tool is code somebody else wrote, reached over
/// a network, doing something this platform cannot inspect - so until an operator says otherwise it
/// is treated as the most dangerous thing it could be: a high-risk write that only an administrator
/// may invoke. Lowering either is a deliberate, per-tool decision recorded in configuration.
///
/// The opposite default - "read, available to everyone, unless you say otherwise" - would mean a
/// server that added a delete_everything tool got it admitted at whatever the blanket setting was.
/// </summary>
public sealed class McpToolOptions
{
    /// <summary>The tool name as the server advertises it.</summary>
    [Required]
    public required string Name { get; set; }

    /// <summary>
    /// Risk class, which decides whether an approval gate applies.
    ///
    /// Defaults to HighRiskWrite: the platform cannot see what an external tool does, and the only
    /// safe assumption about an unknown action is that it changes something.
    /// </summary>
    public RiskLevel Risk { get; set; } = RiskLevel.HighRiskWrite;

    /// <summary>
    /// Permission required to invoke it. Defaults to admin.manage, so an unreviewed tool is not
    /// reachable by an ordinary user before anybody has decided what it is.
    /// </summary>
    [Required]
    public string RequiredPermission { get; set; } = Permissions.AdminManage;

    /// <summary>Per-tool timeout, falling back to the server's when unset.</summary>
    [Range(1, 300)]
    public int? TimeoutSeconds { get; set; }
}

/// <summary>
/// Request limits, tiered by what an operation actually costs.
///
/// Defaults are deliberately generous enough not to obstruct ordinary use and tight enough to
/// bound a runaway client. They are configuration because the right numbers depend on the
/// deployment, the hardware and the provider, and no constant could be right for all three.
/// </summary>
public sealed class RateLimitOptions
{
    public const string SectionName = "RateLimits";

    public WindowLimit Api { get; set; } = new() { PermitLimit = 120, WindowSeconds = 60 };

    public ConcurrencyLimit Ai { get; set; } = new() { ConcurrentRequests = 2, QueueLimit = 4 };

    public BurstLimit Workflows { get; set; } = new()
    {
        Burst = 5,
        TokensPerPeriod = 5,
        ReplenishmentSeconds = 300
    };

    public WindowLimit Mcp { get; set; } = new() { PermitLimit = 60, WindowSeconds = 60 };
}

public sealed class WindowLimit
{
    [Range(1, 100_000)] public int PermitLimit { get; set; } = 120;
    [Range(1, 3600)] public int WindowSeconds { get; set; } = 60;
}

public sealed class ConcurrencyLimit
{
    /// <summary>
    /// In-flight AI requests per caller. Small on purpose: a local model runtime serving several
    /// requests at once slows all of them rather than completing any sooner.
    /// </summary>
    [Range(1, 100)] public int ConcurrentRequests { get; set; } = 2;

    [Range(0, 1000)] public int QueueLimit { get; set; } = 4;
}

public sealed class BurstLimit
{
    /// <summary>Maximum requests that may be made back to back before replenishment matters.</summary>
    [Range(1, 1000)] public int Burst { get; set; } = 5;
    [Range(1, 1000)] public int TokensPerPeriod { get; set; } = 5;
    [Range(1, 86_400)] public int ReplenishmentSeconds { get; set; } = 300;
}

/// <summary>
/// Provider fallback.
///
/// Fallback trades correctness for availability, which is acceptable for a summary and not
/// acceptable for a destructive action. The distinction is configuration rather than a hard-coded
/// rule because which operations a given deployment considers critical is a business decision.
/// </summary>
public sealed class FallbackOptions
{
    public const string SectionName = "Fallback";

    public bool Enabled { get; set; }

    /// <summary>Model role to fall back to when the primary is unavailable.</summary>
    public string? FallbackRole { get; set; }

    /// <summary>
    /// Whether a high-risk operation may fall back to a weaker model.
    ///
    /// False by default, which means a high-risk call fails loudly rather than quietly running on
    /// a model the operator did not choose for it. Degrading the model behind an irreversible
    /// action is not a safe default.
    /// </summary>
    public bool AllowForHighRisk { get; set; }
}
