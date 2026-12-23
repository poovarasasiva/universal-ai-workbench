using Serilog;
using UniversalAIWorkbench.AI.Mcp;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Api.Setup;
using UniversalAIWorkbench.Infrastructure;

// The composition root. Each call below is one concern, implemented in Setup/.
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

// ---- Services ------------------------------------------------------------
// Registration order is preserved on purpose: hosted services, exception handlers and health
// checks all run in the order they are added.
builder.AddWorkbenchOptions();
builder.AddWorkbenchModules();
builder.AddWorkbenchChatServices();
builder.AddWorkbenchWorkflows();
builder.AddWorkbenchBackgroundServices();
builder.Services.AddWorkbenchInfrastructure(builder.Configuration);
builder.AddWorkbenchTelemetry();
builder.AddWorkbenchMcp();
builder.Services.AddWorkbenchIdentity(builder.Configuration, builder.Environment);
builder.Services.AddWorkbenchRateLimiting(builder.Configuration);
builder.AddWorkbenchCache();
builder.AddWorkbenchWebApi();
builder.AddWorkbenchHealthChecks();

var app = builder.Build();

// ---- Startup and request pipeline ----------------------------------------
await app.MigrateAndSeedInDevelopmentAsync();
app.UseWorkbenchPipeline();
app.MapWorkbenchEndpoints();

// Connect to allow-listed external MCP servers before serving traffic, so their tools are already
// capabilities when the first request arrives. Awaited rather than fired and forgotten: a
// capability that appears at some unpredictable point later would make the platform's surface
// depend on timing, and the authorization pipeline resolves by name - a tool that has not arrived
// yet is a 404, not a wait.
//
// It never prevents startup. An unreachable server is logged and skipped inside ConnectAsync.
await app.Services.GetRequiredService<McpCapabilitySource>()
    .ConnectAsync(app.Lifetime.ApplicationStopping);

app.ValidateDeclarations();

app.Run();

/// <summary>Exposed so the integration test host can reference the API entry point.</summary>
public partial class Program;
