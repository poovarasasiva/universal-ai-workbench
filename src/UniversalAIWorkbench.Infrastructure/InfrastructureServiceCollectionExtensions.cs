using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using UniversalAIWorkbench.Application.Approvals;
using UniversalAIWorkbench.Application.Audit;
using UniversalAIWorkbench.Application.Persistence;
using UniversalAIWorkbench.Application.Storage;
using UniversalAIWorkbench.Application.Documents;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Chat;
using UniversalAIWorkbench.Application.Evaluation;
using UniversalAIWorkbench.Application.Memory;
using UniversalAIWorkbench.Application.Tracing;
using UniversalAIWorkbench.Application.Capabilities.Business;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Quotas;
using UniversalAIWorkbench.Application.Rag;
using UniversalAIWorkbench.Application.Research;
using UniversalAIWorkbench.Application.Workflows;
using UniversalAIWorkbench.Infrastructure.Persistence;
using UniversalAIWorkbench.Infrastructure.Rag;

namespace UniversalAIWorkbench.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddWorkbenchInfrastructure(
        this IServiceCollection services, IConfiguration configuration)
    {
        // Order matters: capabilities are listed in the order they are registered.
        services.AddPersistence(configuration);
        services.AddBusinessCapabilities();
        services.AddKnowledge(configuration);
        services.AddResearchAndExecution(configuration);
        services.AddPlatformServices();

        return services;
    }

    /// <summary>PostgreSQL: the DbContext, its factory and the connection string.</summary>
    private static void AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        // Normalised, so a managed provider's postgres:// URI works as given. See ConnectionStrings.
        var connectionString = ConnectionStrings.Postgres(
            configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres must be configured."));

        // Scoped provider: one tenant per request, assigned from the authenticated identity.
        services.AddScoped<TenantProvider>();
        services.AddScoped<ITenantProvider>(sp => sp.GetRequiredService<TenantProvider>());

        services.AddDbContext<WorkbenchDbContext>(options => options
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure(
                maxRetryCount: 3,
                maxRetryDelay: TimeSpan.FromSeconds(5),
                errorCodesToAdd: null)));

        // Factory for work that must outlive or escape the request unit of work - notably audit
        // writes, which have to survive a rolled-back transaction.
        services.AddDbContextFactory<WorkbenchDbContext>(options => options
            .UseNpgsql(connectionString), lifetime: ServiceLifetime.Scoped);
    }

    /// <summary>Orders, customers, incidents, approvals: the business tools and their stores.</summary>
    private static void AddBusinessCapabilities(this IServiceCollection services)
    {
        services.AddScoped<IOrderReadStore, OrderReadStore>();
        services.AddScoped<ICustomerReadStore, CustomerReadStore>();
        services.AddScoped<IAuditSink, DatabaseAuditSink>();

        services.AddScoped<ICapability, GetOrderStatus>();
        services.AddScoped<ICapability, GetCustomerOrders>();
        services.AddScoped<ICapability, SearchOrders>();
        services.AddScoped<ICapability, GetCustomer>();
        services.AddScoped<ICapability, SearchCustomers>();
        services.AddScoped<ICapability, SearchIncidents>();
        services.AddScoped<ICapability, CancelOrder>();
        services.AddScoped<IOrderWriteStore, OrderWriteStore>();

        // One implementation serves both ports: the gate the invoker consults, and the service the
        // API uses. They are separate interfaces because they have different callers and different
        // permissions, but splitting the storage would mean two views of one decision.
        services.AddScoped<Approvals.ApprovalStore>();
        services.AddScoped<IApprovalGate>(sp => sp.GetRequiredService<Approvals.ApprovalStore>());
        services.AddScoped<IApprovalService>(sp => sp.GetRequiredService<Approvals.ApprovalStore>());
        services.AddScoped<IIncidentReadStore, IncidentReadStore>();
        services.AddScoped<IWorkflowStateStore, WorkflowStateStore>();
    }

    /// <summary>RAG: vector store, document parsers and document storage.</summary>
    private static void AddKnowledge(this IServiceCollection services, IConfiguration configuration)
    {
        // Shared by every Azure adapter so they hold one token cache between them.
        services.AddSingleton<Cloud.AzureCredentialFactory>();

        services.AddWorkbenchVectorStore(configuration);
        services.AddScoped<IDocumentStore, DocumentStore>();
        services.AddScoped<Retriever>();
        services.AddScoped<IngestionService>();

        // ---- Documents ----
        services.AddSingleton<IDocumentParser, Documents.PlainTextParser>();
        services.AddSingleton<IDocumentParser, Documents.CsvParser>();
        services.AddSingleton<IDocumentParser, Documents.JsonParser>();
        services.AddSingleton<IDocumentParser, Documents.PdfParser>();
        services.AddSingleton<IDocumentParser, Documents.DocxParser>();
        services.AddSingleton<DocumentParserRegistry>();
        var documentStorage = ProviderSetting.Read(
            configuration, "Documents:Storage", DocumentStorageProvider.LocalDisk);

        if (documentStorage == DocumentStorageProvider.AzureBlobStorage)
        {
            services.AddSingleton<Application.Storage.IDocumentStorage, Documents.BlobDocumentStorage>();
        }
        else
        {
            services.AddSingleton<Application.Storage.IDocumentStorage, Documents.LocalFileStorage>();
        }
    }

    /// <summary>Web search, page fetching and sandboxed code.</summary>
    private static void AddResearchAndExecution(this IServiceCollection services, IConfiguration configuration)
    {
        // ---- Deep research ----
        //
        // The outbound policy is built once from configuration. A singleton rather than something
        // read per request, so the set of reachable destinations is fixed at startup and cannot be
        // influenced by anything that happens during a run.
        var researchSection = configuration.GetSection(ResearchOptions.SectionName);
        var allowedHosts = configuration
            .GetSection($"{SecurityOptions.SectionName}:{nameof(SecurityOptions.AllowedOutboundHosts)}")
            .Get<string[]>() ?? [];

        services.AddSingleton(new OutboundUrlPolicy(allowedHosts));
        services.AddSingleton<IWebContentFetcher, Research.SafeHttpFetcher>();

        // The provider is chosen here, once, by name. This is the whole of the local-to-hosted
        // switch: no business-logic branch anywhere asks which provider is in use, and adding one
        // would mean every caller had to learn about providers.
        var provider = researchSection[nameof(ResearchOptions.Provider)] ?? "none";

        switch (provider.ToLowerInvariant())
        {
            case "searxng":
                services.AddHttpClient<IWebSearch, Research.SearxNgWebSearch>(client =>
                    client.Timeout = TimeSpan.FromSeconds(20));
                break;

            case "brave":
                services.AddHttpClient<IWebSearch, Research.BraveWebSearch>(client =>
                    client.Timeout = TimeSpan.FromSeconds(20));
                break;

            default:
                // Including any unrecognised name. Falling back to "off" rather than throwing
                // keeps a typo in configuration from taking the whole application down, and the
                // refusal a caller gets names the setting to fix.
                services.AddSingleton<IWebSearch, Research.DisabledWebSearch>();
                break;
        }

        services.AddScoped<ICapability, WebSearchCapability>();
        services.AddScoped<ICapability, FetchPageCapability>();
        services.AddScoped<ICapability, RunCodeCapability>();
    }

    /// <summary>Quotas, policy, memory, notifications, tracing and the capability pipeline.</summary>
    private static void AddPlatformServices(this IServiceCollection services)
    {
        // Quotas. Scoped because they reach the database; the pipeline resolves them per call
        // through a scope factory, since it is itself a singleton.
        services.AddScoped<ITokenQuotaStore, TokenQuotaStore>();
        services.AddScoped<TokenQuotaGuard>();

        // Scoped: one recorder per request, so a stream shows that request's work and nobody
        // else's. Registered here rather than in the API project because the publishers - the
        // invoker, the chat service, the retriever - live below it.
        services.AddScoped<Application.Activity.ActivityRecorder>();

        // Capability policy: an administrator's stored decisions, enforced on every call.
        services.AddMemoryCache();
        services.AddScoped<ICapabilityPolicyStore, CapabilityPolicyStore>();
        services.AddScoped<IConversationStore, ConversationStore>();

        // The real sink is registered either way and decides per call, rather than the container
        // choosing once at startup: tracing is an IOptionsMonitor setting, and a registration
        // fixed at boot would ignore a change to it.
        // Stateless and thread-safe: the compiled patterns are static. A singleton avoids
        // rebuilding them per request on a path that runs for every traced step.
        services.AddSingleton<Application.Security.IPiiDetector, Application.Security.PiiDetector>();

        // Both singletons: what a tenant is allowed to use and what a model can do are properties
        // of the deployment's configuration, not of a request.
        services.AddSingleton<Application.Configuration.ITenantAiOverrides,
            Application.Configuration.TenantAiOverrides>();
        services.AddSingleton<Application.Configuration.IModelSelectionPolicy,
            Application.Configuration.ModelSelectionPolicy>();

        // Always registered, because the webhook sender falls back to it and because a
        // deployment with no webhook still needs the notification to land somewhere.
        services.AddSingleton<Notifications.LoggingNotificationSender>();

        services.AddHttpClient<Application.Notifications.INotificationSender,
            Notifications.WebhookNotificationSender>(client =>
        {
            // Short, because nothing waits on this: the notification has already been logged by
            // the time the request goes out, and a slow webhook must not hold a scope open.
            client.Timeout = TimeSpan.FromSeconds(5);
        });

        services.AddScoped<IExecutionTraceSink, ExecutionTraceSink>();
        services.AddScoped<IWorkflowQueue, WorkflowQueue>();
        services.AddScoped<IMemoryStore, MemoryStore>();
        services.AddScoped<IEvaluationStore, EvaluationStore>();

        // One class, two ports. They are separate interfaces because reading and writing the
        // keyword index have different callers and different failure consequences, but there is no
        // second implementation of either and pretending otherwise would be ceremony.
        services.AddScoped<LexicalSearchStore>();
        services.AddScoped<ILexicalSearch>(services => services.GetRequiredService<LexicalSearchStore>());
        services.AddScoped<ILexicalIndexWriter>(services => services.GetRequiredService<LexicalSearchStore>());
        services.AddScoped<ICapability, RememberCapability>();
        services.AddScoped<ICapability, ForgetCapability>();

        // Available to every agent, deliberately. An agent that can act but cannot ask has only
        // one way to handle not knowing something, and that is to guess.
        services.AddScoped<ICapability, AskUserCapability>();

        services.AddScoped<IRunJournal, RunJournalStore>();
        services.AddScoped<IRunCheckpointStore, RunCheckpointStore>();
        services.AddScoped<ICapabilityIdempotencyStore, CapabilityIdempotencyStore>();

        // Registered whether or not code execution is enabled. The runner decides per call from
        // the options monitor, so switching it on does not need a restart - and a registration
        // fixed at boot would ignore the setting it is supposed to obey.
        services.AddSingleton<Application.Execution.ISandboxedCodeRunner, Execution.DockerCodeRunner>();

        // Scoped alongside its store: it holds no state of its own, but the store it wraps owns a
        // DbContext factory and belongs to the request.
        services.AddScoped<ConversationService>();
        services.AddScoped<CapabilityPolicyEvaluator>();

        // Scoped, like the capabilities it holds - most reach the database. The static source is
        // the DI registrations; external MCP tools arrive through their own singleton source.
        services.AddScoped<ICapabilitySource, StaticCapabilitySource>();
        services.AddScoped<CapabilityRegistry>();
        services.AddScoped<CapabilityAuthorizer>();
        services.AddScoped<CapabilityInvoker>();
    }
}
