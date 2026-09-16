using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Azure.Monitor.OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;
using Serilog;
using UniversalAIWorkbench.AI;
using UniversalAIWorkbench.AI.Chat;
using UniversalAIWorkbench.Api.Endpoints;
using UniversalAIWorkbench.Api.Mcp;
using UniversalAIWorkbench.AI.Mcp;
using UniversalAIWorkbench.Application.Guardrails;
using UniversalAIWorkbench.AI.Tools;
using UniversalAIWorkbench.AI.Rag;
using UniversalAIWorkbench.AI.Agents;
using UniversalAIWorkbench.AI.Structured;
using UniversalAIWorkbench.AI.Workflows;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Infrastructure;
using UniversalAIWorkbench.Infrastructure.Persistence;
using UniversalAIWorkbench.AI.Middleware;
using UniversalAIWorkbench.Api.HealthChecks;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Agents;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Modules;
using UniversalAIWorkbench.Application.Security;
using UniversalAIWorkbench.Modules.HrPolicy;
using UniversalAIWorkbench.Application.Execution;
using UniversalAIWorkbench.Application.Configuration;

var builder = WebApplication.CreateBuilder(args);

// ---- Key Vault -----------------------------------------------------------
// Added before anything reads configuration, because everything after this point may depend on a
// secret that lives there.
//
// Secrets arrive as configuration rather than through a client the application calls. Nothing in
// the codebase knows a secret came from a vault: the same code reads AI:AzureOpenAI:ApiKey whether
// it came from Key Vault, an environment variable, or user secrets on a laptop. That is what keeps
// every component testable without a cloud dependency.
AzureKeyVaultConfiguration.AddIfConfigured(builder.Configuration, builder.Environment);

// ---- Logging -------------------------------------------------------------
// Structured JSON logs in every environment; readable console locally. Serilog is configured
// entirely from configuration so log sinks and levels change without a rebuild.
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());

// ---- Options -------------------------------------------------------------
builder.Services.AddOptions<WorkflowOptions>()
    .Bind(builder.Configuration.GetSection(WorkflowOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<SecurityOptions>()
    .Bind(builder.Configuration.GetSection(SecurityOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<RagOptions>()
    .Bind(builder.Configuration.GetSection(RagOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<AzureOptions>()
    .Bind(builder.Configuration.GetSection(AzureOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<QuotaOptions>()
    .Bind(builder.Configuration.GetSection(QuotaOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<ConversationOptions>()
    .Bind(builder.Configuration.GetSection(ConversationOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<TraceOptions>()
    .Bind(builder.Configuration.GetSection(TraceOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<ApprovalOptions>()
    .Bind(builder.Configuration.GetSection(ApprovalOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<NotificationOptions>()
    .Bind(builder.Configuration.GetSection(NotificationOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<ModelReasoningOptions>()
    .Bind(builder.Configuration.GetSection(ModelReasoningOptions.SectionName));

builder.Services.AddOptions<ModelSelectionOptions>()
    .Bind(builder.Configuration.GetSection(ModelSelectionOptions.SectionName));

// Bound from the root rather than from a "Tenants" section, because the shape is
// Tenants:{id}:AI:Chat and the dictionary key is the tenant id itself.
builder.Services.AddOptions<TenantAiOptions>()
    .Bind(builder.Configuration);

builder.Services.AddOptions<ModelCapabilityOptions>()
    .Bind(builder.Configuration.GetSection(ModelCapabilityOptions.SectionName));
builder.Services.AddOptions<UniversalAIWorkbench.AI.Evaluation.EvaluationOptions>()
    .Bind(builder.Configuration.GetSection(
        UniversalAIWorkbench.AI.Evaluation.EvaluationOptions.SectionName));
builder.Services.AddOptions<UniversalAIWorkbench.Application.Memory.MemoryOptions>()
    .Bind(builder.Configuration.GetSection(
        UniversalAIWorkbench.Application.Memory.MemoryOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<CodeExecutionOptions>()
    .Bind(builder.Configuration.GetSection(CodeExecutionOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<MultimodalOptions>()
    .Bind(builder.Configuration.GetSection(MultimodalOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<PlanningOptions>()
    .Bind(builder.Configuration.GetSection(PlanningOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<PricingOptions>()
    .Bind(builder.Configuration.GetSection(PricingOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<UniversalAIWorkbench.Application.Agents.AgentOptions>()
    .Bind(builder.Configuration.GetSection(UniversalAIWorkbench.Application.Agents.AgentOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
// ---- Modules -------------------------------------------------------------------------------
//
// Everything a module contributes - capabilities, permissions, agents - arrives through here. The
// acceptance test for the whole idea is that adding one changes no file in core, so this list is
// the single place a deployment names the modules it wants.
IWorkbenchModule[] modules = [new HrPolicyModule()];

foreach (var module in modules)
{
    builder.Services.AddSingleton(module);

    // Each module registers its own services - capabilities above all - into the same container
    // everything else uses. By the time anything invokes one, a module's capability is
    // indistinguishable from a first-party one, which is the whole point.
    module.ConfigureServices(builder.Services);
}

builder.Services.AddSingleton<ModuleRegistry>();
builder.Services.AddSingleton<IPermissionSource, CorePermissions>();
builder.Services.AddSingleton<IPermissionSource, ModulePermissionSource>();
builder.Services.AddSingleton<PermissionRegistry>();

builder.Services.AddSingleton<UniversalAIWorkbench.Application.Agents.AgentRegistry>();

// Stateless: it resolves a definition and renders it. The per-run provenance it reports to is
// ambient, so this needs no lifetime of its own.
builder.Services.AddSingleton<UniversalAIWorkbench.Application.Agents.AgentPromptResolver>();
builder.Services.AddOptions<ResearchOptions>()
    .Bind(builder.Configuration.GetSection(ResearchOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<FeatureOptions>()
    .Bind(builder.Configuration.GetSection(FeatureOptions.SectionName))
    .ValidateOnStart();

// ---- AI ------------------------------------------------------------------
builder.Services.AddWorkbenchAi(builder.Configuration);
builder.Services.AddSingleton<InputGuardrail>();
builder.Services.AddSingleton<AttachmentGuardrail>();
builder.Services.AddSingleton<ChatService>();
builder.Services.AddScoped<CapabilityToolFactory>();
builder.Services.AddScoped<GroundedAnswerService>();
builder.Services.AddSingleton<StructuredOutputService>();
builder.Services.AddSingleton<WorkbenchAgents>();
// Scoped, not singleton: it routes through IntentCatalog, which reads the scoped workflow
// registry. A singleton router would capture one request's registry and keep it for the process.
builder.Services.AddScoped<IntentRouter>();
builder.Services.AddScoped<UniversalAIWorkbench.Application.Workflows.IntentCatalog>();
builder.Services.AddScoped<CapabilityToolProvider, WorkflowCapabilityToolProvider>();
builder.Services.AddScoped<WorkflowEngine>();
builder.Services.AddScoped<WorkflowRegistry>();
builder.Services.AddScoped<IWorkflow, GeneralAssistantWorkflow>();
builder.Services.AddScoped<IWorkflow, KnowledgeRagWorkflow>();
builder.Services.AddScoped<IWorkflow, OrderStatusWorkflow>();
builder.Services.AddScoped<IWorkflow, IncidentInvestigationWorkflow>();
builder.Services.AddScoped<IWorkflow, OrderActionWorkflow>();
builder.Services.AddScoped<IWorkflow, DeepResearchWorkflow>();
builder.Services.AddScoped<IWorkflow, GoalWorkflow>();

// One workflow that runs any configured agent, which is what makes "define an agent in
// configuration and run it" true rather than aspirational.
builder.Services.AddScoped<IWorkflow, AgentRunWorkflow>();
builder.Services.AddScoped<AgentRuntime>();
builder.Services.AddScoped<UniversalAIWorkbench.AI.Evaluation.EvalRunner>();

// Deterministic checks, available to any agent that names them. Registered as a set so a module
// can contribute its own without this list being edited.
builder.Services.AddSingleton<IAgentEvaluator, NonEmptyAnswerEvaluator>();
builder.Services.AddSingleton<IAgentEvaluator, GroundedAnswerEvaluator>();
builder.Services.AddSingleton<BackgroundWorkflowRunner>();
builder.Services.AddSingleton<IBackgroundWorkflowRunner>(sp => sp.GetRequiredService<BackgroundWorkflowRunner>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackgroundWorkflowRunner>());

// Closes out runs abandoned by a restart. Only ones past their own timeout, so a second instance
// cannot mark a first instance's live runs as failed when it boots.
builder.Services.AddHostedService<StaleWorkflowReconciler>();

// Acts on approvals nobody answered. Without it an expired approval left its run waiting for a
// person who was never coming, indistinguishable in the queue from one still being considered.
builder.Services.AddHostedService<ApprovalTimeoutService>();

// Starts scheduled work by writing to the same queue a person would, so a scheduled run carries
// the same tenancy, budgets and audit trail as one somebody asked for.
builder.Services.AddHostedService<ScheduleService>();

// Runs whether or not tracing is on, so that switching it off clears what was already collected
// rather than leaving it until somebody switches it back on.
builder.Services.AddHostedService<TraceRetentionService>();

// ---- Infrastructure ------------------------------------------------------
builder.Services.AddWorkbenchInfrastructure(builder.Configuration);

// ---- Observability -------------------------------------------------------
var serviceName = builder.Environment.ApplicationName;
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService(serviceName))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddSource("UniversalAIWorkbench.AI")
        .AddSource(UniversalAIWorkbench.Application.Observability.WorkbenchTelemetry.ActivitySourceName)
        .AddOtlpExporter())
    .WithMetrics(metrics => metrics
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddMeter(TokenUsageTracker.MeterName)
        .AddMeter(UniversalAIWorkbench.Application.Observability.WorkbenchTelemetry.MeterName)
        .AddOtlpExporter());

// Application Insights as an OpenTelemetry exporter rather than a second SDK alongside it.
//
// The alternative - the Application Insights SDK - would mean two instrumentation stacks
// collecting the same spans, and traces that agree with each other only by coincidence. As an
// exporter it is a destination for telemetry that is already being produced, so the local and
// cloud profiles observe exactly the same things and differ only in where it is sent.
var monitorConnectionString = builder.Configuration[
    $"{AzureOptions.SectionName}:{nameof(AzureOptions.Monitor)}:"
    + $"{nameof(AzureMonitorOptions.ConnectionString)}"];

if (!string.IsNullOrWhiteSpace(monitorConnectionString))
{
    builder.Services.AddOpenTelemetry()
        .WithTracing(tracing => tracing.AddAzureMonitorTraceExporter(options =>
            options.ConnectionString = monitorConnectionString))
        .WithMetrics(metrics => metrics.AddAzureMonitorMetricExporter(options =>
            options.ConnectionString = monitorConnectionString));
}

// ---- MCP ------------------------------------------------------------------
builder.Services.AddOptions<McpOptions>()
    .Bind(builder.Configuration.GetSection(McpOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();

// The outbound client is registered regardless of the server surface: consuming external MCP
// tools and publishing our own are independent decisions. It connects lazily, so registering it
// costs nothing when no servers are configured.
// Singleton: it owns live connections to external servers. Registered as a capability source as
// well as itself, so the scoped registry picks up whatever has connected - and so the one place
// that answers "what can this platform do" needs no knowledge of MCP.
builder.Services.AddSingleton<McpCapabilitySource>();
builder.Services.AddSingleton<UniversalAIWorkbench.Application.Capabilities.ICapabilitySource>(
    services => services.GetRequiredService<McpCapabilitySource>());

// Gated on the feature flag: a deployment that does not want an MCP surface should not have one
// listening at all.
if (builder.Configuration.GetValue<bool>($"{FeatureOptions.SectionName}:Mcp"))
{
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddWorkbenchMcpServer(builder.Configuration);
}

// ---- Identity -------------------------------------------------------------
builder.Services.AddWorkbenchIdentity(builder.Configuration, builder.Environment);

// ---- Resilience -----------------------------------------------------------
builder.Services.AddOptions<RateLimitOptions>()
    .Bind(builder.Configuration.GetSection(RateLimitOptions.SectionName))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddOptions<FallbackOptions>()
    .Bind(builder.Configuration.GetSection(FallbackOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddWorkbenchRateLimiting(builder.Configuration);

// Redis backs idempotency so a replayed key is recognised across instances. Without a shared
// store, a retry that lands on a different instance would execute a second time - exactly the
// case idempotency exists to prevent.
var redisConnection = ConnectionStrings.Redis(
    builder.Configuration.GetConnectionString("Redis") ?? string.Empty);
if (!string.IsNullOrWhiteSpace(redisConnection))
{
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = redisConnection;
        options.InstanceName = "workbench:";
    });
}
else
{
    // In-memory keeps single-instance development working, and is explicitly not sufficient for
    // a scaled-out deployment.
    builder.Services.AddDistributedMemoryCache();
}

// ---- Front-end origin ------------------------------------------------------
// CORS is registered only in Development, for the Angular dev server. In production the UI is
// served from the same origin as the API, so no cross-origin policy is needed - and a permissive
// policy that exists only because it was convenient locally is how one ends up shipped.
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddCors(cors => cors.AddPolicy(
        "frontend",
        policy => policy
            .WithOrigins("http://localhost:4200")
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders("X-Correlation-Id", "Idempotency-Replayed", "Retry-After")));
}

// ---- API surface ---------------------------------------------------------
builder.Services.AddProblemDetails();

// Registered before the default handler so an exhausted token budget becomes 429 rather than 500.
builder.Services.AddExceptionHandler<TokenQuotaExceptionHandler>();

// Registered after the quota handler and before the default. Each handler answers for exactly one
// condition and returns false for everything else, so order only decides which gets asked first.
builder.Services.AddExceptionHandler<ConcurrencyExceptionHandler>();
builder.Services.AddExceptionHandler<MalformedBodyExceptionHandler>();
builder.Services.AddWorkbenchOpenApi();

// ---- Health --------------------------------------------------------------
// Readiness verifies only dependencies the application genuinely cannot serve without.
// Optional integrations must never be able to mark the whole application unhealthy.
var healthChecks = builder.Services.AddHealthChecks();

var aiProvider = builder.Configuration.GetValue<AiProvider>($"{AiOptions.SectionName}:Provider");
if (aiProvider == AiProvider.Ollama)
{
    healthChecks.AddCheck<OllamaHealthCheck>(
        "ollama", HealthStatus.Unhealthy, tags: ["ready", "ai"]);
}

healthChecks.AddDbContextCheck<WorkbenchDbContext>("postgres", tags: ["ready", "data"]);

// Gated on the feature flag: a deployment with RAG disabled must not be marked unhealthy for a
// dependency it never calls.
if (builder.Configuration.GetValue<bool>($"{FeatureOptions.SectionName}:Rag"))
{
    // Matched to the configured vector store, not registered unconditionally.
    //
    // The Qdrant check takes a QdrantClient, which is not registered when Azure AI Search is
    // selected - so leaving it in place turned /health into an unresolvable-service exception
    // rather than a health report. A health endpoint that throws is worse than one that reports
    // unhealthy: it looks like the application is broken in some unrelated way.
    var configuredVectorStore = builder.Configuration.GetValue(
        $"{RagOptions.SectionName}:VectorStore", VectorStoreProvider.Qdrant);

    if (configuredVectorStore == VectorStoreProvider.AzureAISearch)
    {
        healthChecks.AddCheck<AzureAISearchHealthCheck>(
            "azure-ai-search", HealthStatus.Unhealthy, tags: ["ready", "rag"]);
    }
    else
    {
        healthChecks.AddCheck<QdrantHealthCheck>("qdrant", HealthStatus.Unhealthy, tags: ["ready", "rag"]);
    }
}

var app = builder.Build();

// Migrations and seeding run in system context, outside any tenant. Doing this at startup is
// appropriate for local development; production deploys apply migrations as a separate step so a
// rolling deployment cannot have two versions racing to alter the same schema.
if (app.Environment.IsDevelopment())
{
    await using var scope = app.Services.CreateAsyncScope();
    var tenantProvider = scope.ServiceProvider.GetRequiredService<TenantProvider>();
    tenantProvider.AssignSystemContext();

    var db = scope.ServiceProvider.GetRequiredService<WorkbenchDbContext>();
    var startupLogger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");

    await db.Database.MigrateAsync();
    await SeedData.SeedAsync(db, startupLogger, CancellationToken.None);
}

app.UseSerilogRequestLogging();
app.UseMiddleware<CorrelationIdMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.UseCors("frontend");
}

// Idempotency runs BEFORE rate limiting, deliberately.
//
// A replayed request is semantically the same operation as the original, which already paid its
// token. It provokes no new work - it is a cache read - so charging it again would throttle a
// correctly-retrying client faster than one that retries carelessly without a key, which is
// precisely backwards.
//
// Everything that is not a replay falls through to the limiter and is charged normally, so the
// budget still bounds real work. Volumetric floods of replayed keys are a packet-level concern
// for the ingress or reverse proxy; application rate limiting here exists to bound expensive
// work, not traffic.
app.UseAuthentication();
app.UseAuthorization();

// After authentication, because before it there is no tenant claim to read. Labels the flow for
// token metering only - it authorizes nothing, and every endpoint still resolves its own
// CallerContext for that.
app.UseMiddleware<AmbientTenantMiddleware>();

app.UseMiddleware<IdempotencyMiddleware>();
app.UseRateLimiter();

// Consistent ProblemDetails for every unhandled failure; stack traces are logged, never returned.
app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    // AllowAnonymous, and this was the bug rather than a nicety.
    //
    // The authorization fallback policy requires an authenticated caller for anything that does
    // not opt out, which is the right default and also applied to these two. So opening the API
    // reference in a browser - which has no bearer token - returned 401, and the documentation
    // appeared to be missing rather than protected.
    //
    // Safe because this block only runs in Development. In any other environment the reference is
    // not mapped at all.
    app.MapOpenApi().AllowAnonymous();
    app.MapScalarApiReference(options => options
        .WithTitle("AI Workbench API")
        // Pre-selects the auth scheme so the token box is visible without hunting for it.
        .AddPreferredSecuritySchemes("bearer")
        .WithTheme(ScalarTheme.BluePlanet))
        .AllowAnonymous();
}

// Liveness answers "is the process running"; it must never touch a dependency.
app.MapHealthChecks("/health/live", new()
{
    Predicate = _ => false
}).AllowAnonymous();

app.MapHealthChecks("/health/ready", new()
{
    Predicate = check => check.Tags.Contains("ready"),

    // Names the failing dependency in the body. The status code is unchanged, so the container
    // healthcheck and CI, which read only the code, are unaffected.
    ResponseWriter = HealthReportWriter.WriteAsync
}).AllowAnonymous();

// The local token issuer is mapped only in Development, so it is unreachable elsewhere by
// construction rather than by a flag that could be set wrongly.
if (app.Environment.IsDevelopment())
{
    app.MapDevelopmentTokenEndpoints();
    app.MapDevelopmentSeedEndpoints();
}

app.MapChatEndpoints();
app.MapConversationEndpoints();
app.MapKnowledgeEndpoints();
app.MapWorkflowEndpoints();
app.MapApprovalEndpoints();
app.MapAuditEndpoints();
app.MapTraceEndpoints();
app.MapAgentEndpoints();
app.MapMemoryEndpoints();
app.MapUsageEndpoints();
app.MapScheduleEndpoints();
app.MapA2AEndpoints();
app.MapEvaluationEndpoints();
app.MapFeedbackEndpoints();
app.MapDocumentEndpoints();
app.MapCapabilityPolicyEndpoints();

if (app.Configuration.GetValue<bool>($"{FeatureOptions.SectionName}:Mcp"))
{
    // Streamable HTTP transport. Authentication and tenant binding happen inside the handlers,
    // which route every call through the same capability invoker as the HTTP surface.
    app.MapMcp("/mcp").RequireRateLimiting(RateLimiting.Mcp);
}

app.MapHealthChecks("/health", new()
{
    ResponseWriter = HealthReportWriter.WriteAsync
}).AllowAnonymous();

// Connect to allow-listed external MCP servers before serving traffic, so their tools are already
// capabilities when the first request arrives. Awaited rather than fired and forgotten: a
// capability that appears at some unpredictable point later would make the platform's surface
// depend on timing, and the authorization pipeline resolves by name - a tool that has not arrived
// yet is a 404, not a wait.
//
// It never prevents startup. An unreachable server is logged and skipped inside ConnectAsync.
await app.Services.GetRequiredService<McpCapabilitySource>()
    .ConnectAsync(app.Lifetime.ApplicationStopping);

// Every capability and workflow must require a permission somebody actually defines.
//
// A capability declaring 'oder.read' used to register perfectly happily and then refuse every
// caller for ever - no role grants a permission nobody has heard of - so the symptom was a
// capability that silently never ran, with no error anywhere, caused by a transposed letter.
//
// After the MCP connect, because external tools are capabilities too and carry a configured
// permission that is just as capable of being misspelled.
using (var validation = app.Services.CreateScope())
{
    var permissions = validation.ServiceProvider.GetRequiredService<PermissionRegistry>();

    var declarations = validation.ServiceProvider
        .GetRequiredService<UniversalAIWorkbench.Application.Capabilities.CapabilityRegistry>()
        .Descriptors
        .Select(descriptor => ($"capability {descriptor.Name}", descriptor.RequiredPermission))
        .Concat(validation.ServiceProvider
            .GetRequiredService<UniversalAIWorkbench.Application.Workflows.WorkflowRegistry>()
            .Definitions
            .Select(definition => ($"workflow {definition.Name}", definition.RequiredPermission)));

    // Throws, which fails startup. A deployment whose permissions do not line up is not one that
    // should accept traffic and discover it a request at a time.
    permissions.Validate(declarations);

    app.Logger.LogInformation(
        "{Permissions} permission(s) defined across the platform and {Modules} module(s).",
        permissions.All.Count,
        validation.ServiceProvider.GetRequiredService<ModuleRegistry>().Modules.Count);

    // Reported at startup because the whole failure mode of this setting is looking applied when
    // it is not. An operator who configured effort and sees nothing here knows immediately that
    // the section did not bind, rather than concluding the model is ignoring it.
    var reasoning = validation.ServiceProvider
        .GetRequiredService<Microsoft.Extensions.Options.IOptions<ModelReasoningOptions>>().Value;

    app.Logger.LogInformation(
        "Reasoning effort configured for: {Roles}",
        reasoning.Roles.Count == 0
            ? "nothing"
            : string.Join(", ", reasoning.Roles.Select(entry => $"{entry.Key}={entry.Value}")));
}

app.Run();

/// <summary>Exposed so the integration test host can reference the API entry point.</summary>
public partial class Program;
