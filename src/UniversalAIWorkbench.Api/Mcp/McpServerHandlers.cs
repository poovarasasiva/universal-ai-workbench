using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using UniversalAIWorkbench.Api.Infrastructure;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Domain.Security;
using UniversalAIWorkbench.Infrastructure.Persistence;

namespace UniversalAIWorkbench.Api.Mcp;

/// <summary>
/// MCP server surface.
///
/// The design rule is that MCP is a transport, not a trust boundary of its own. A tool call
/// arriving over MCP goes through exactly the same <see cref="CapabilityInvoker"/> as one from the
/// chat surface, so it gets the same authorization, tenant scoping, timeout, result bounding and
/// audit record. Nothing here can reach a capability handler by another route.
///
/// Handlers are used rather than statically registered tools because the exposed surface depends
/// on who is asking. A static tool list would be identical for every caller, which would either
/// leak the existence of capabilities a caller may not use, or force the authorization decision to
/// happen too late to shape what they are told about.
/// </summary>
public static class McpServerHandlers
{
    public static IMcpServerBuilder AddWorkbenchMcpServer(
        this IServiceCollection services, IConfiguration configuration)
    {
        var builder = services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "universal-ai-workbench",
                    Version = "1.0.0"
                };
            })
            .WithHttpTransport();

        builder.WithListToolsHandler(ListToolsAsync);
        builder.WithCallToolHandler(CallToolAsync);
        builder.WithListResourceTemplatesHandler(ListResourceTemplatesAsync);
        builder.WithReadResourceHandler(ReadResourceAsync);
        builder.WithListPromptsHandler(ListPromptsAsync);
        builder.WithGetPromptHandler(GetPromptAsync);

        return builder;
    }

    /// <summary>
    /// Advertises only capabilities that are both opted in to MCP and permitted to this caller.
    ///
    /// Filtering by permission at listing time, not just at call time, means a caller is never told
    /// about a capability they cannot use. Tool names and descriptions are themselves information
    /// about what the system can do.
    /// </summary>
    private static ValueTask<ListToolsResult> ListToolsAsync(
        RequestContext<ListToolsRequestParams> context, CancellationToken cancellationToken)
    {
        var (caller, registry, _) = Resolve(context);

        var tools = registry.McpExposed
            .Select(capability => capability.Descriptor)
            .Where(descriptor => caller.Has(descriptor.RequiredPermission))
            .Select(descriptor => new Tool
            {
                Name = descriptor.Name,
                Description = descriptor.Description,
                InputSchema = descriptor.InputSchema
            })
            .ToList();

        return ValueTask.FromResult(new ListToolsResult { Tools = tools });
    }

    private static async ValueTask<CallToolResult> CallToolAsync(
        RequestContext<CallToolRequestParams> context, CancellationToken cancellationToken)
    {
        var (caller, registry, services) = Resolve(context);

        var name = context.Params?.Name;
        if (string.IsNullOrWhiteSpace(name))
        {
            return Failure("A tool name is required.");
        }

        // An MCP client may only call capabilities that were opted in to MCP. Without this, the
        // MCP surface would silently expose every registered capability, and opting in would mean
        // nothing.
        var exposed = registry.McpExposed.Any(capability =>
            string.Equals(capability.Descriptor.Name, name, StringComparison.Ordinal));

        if (!exposed)
        {
            return Failure($"No MCP tool named '{name}' is available.");
        }

        // Serialized through the shared capability options so the MCP path produces exactly the
        // same argument shape the HTTP path does - one representation, one set of validation
        // behaviour, no second dialect to keep in sync.
        var arguments = context.Params?.Arguments is { } supplied
            ? JsonSerializer.SerializeToElement(supplied, CapabilityJson.Options)
            : JsonSerializer.Deserialize<JsonElement>("{}");

        var invoker = services.GetRequiredService<CapabilityInvoker>();

        var result = await invoker
            .InvokeAsync(name, arguments, caller, new CapabilityInvocationContext(), cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            // Returned as a tool error rather than thrown, which is what the protocol expects and
            // what lets a client adapt. The message is the safe one; detail stays in the logs.
            return Failure(result.Error!.Message);
        }

        if (result.Value.RequiresApproval)
        {
            return Failure(
                $"'{name}' requires human approval and has NOT been performed. "
                + "Request approval through the workbench before retrying.");
        }

        var json = JsonSerializer.Serialize(result.Value.Output!.Data, CapabilityJson.Options);

        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = json }]
        };
    }

    /// <summary>
    /// Resource templates for addressable business objects. Resources are read-only by definition,
    /// which is why they are a natural fit for these and why no write operation is exposed this way.
    /// </summary>
    private static ValueTask<ListResourceTemplatesResult> ListResourceTemplatesAsync(
        RequestContext<ListResourceTemplatesRequestParams> context, CancellationToken cancellationToken)
    {
        var (caller, _, _) = Resolve(context);

        var templates = new List<ResourceTemplate>();

        if (caller.Has(Permissions.CustomerRead))
        {
            templates.Add(new ResourceTemplate
            {
                UriTemplate = "customer://{code}",
                Name = "Customer",
                Description = "A customer profile by customer code, for example customer://CUST-1001.",
                MimeType = "application/json"
            });
        }

        if (caller.Has(Permissions.OrderRead))
        {
            templates.Add(new ResourceTemplate
            {
                UriTemplate = "order://{code}",
                Name = "Order",
                Description = "An order and its shipment status, for example order://ORD-1001.",
                MimeType = "application/json"
            });
        }

        return ValueTask.FromResult(new ListResourceTemplatesResult { ResourceTemplates = templates });
    }

    /// <summary>
    /// Resolves a resource URI by routing it to the capability that owns that data, so a resource
    /// read is authorized and audited identically to a tool call.
    /// </summary>
    private static async ValueTask<ReadResourceResult> ReadResourceAsync(
        RequestContext<ReadResourceRequestParams> context, CancellationToken cancellationToken)
    {
        var (caller, _, services) = Resolve(context);

        var uri = context.Params?.Uri ?? string.Empty;

        var (capabilityName, argumentName, code) = uri switch
        {
            _ when uri.StartsWith("customer://", StringComparison.Ordinal) =>
                ("get_customer", "customerCode", uri["customer://".Length..]),
            _ when uri.StartsWith("order://", StringComparison.Ordinal) =>
                ("get_order_status", "orderCode", uri["order://".Length..]),
            _ => (string.Empty, string.Empty, string.Empty)
        };

        if (capabilityName.Length == 0 || code.Length == 0)
        {
            throw new InvalidOperationException($"Unsupported resource URI '{uri}'.");
        }

        var arguments = JsonSerializer.SerializeToElement(
            new Dictionary<string, string> { [argumentName] = code }, CapabilityJson.Options);

        var invoker = services.GetRequiredService<CapabilityInvoker>();

        var result = await invoker
            .InvokeAsync(capabilityName, arguments, caller, new CapabilityInvocationContext(), cancellationToken)
            .ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Error!.Message);
        }

        return new ReadResourceResult
        {
            Contents =
            [
                new TextResourceContents
                {
                    Uri = uri,
                    MimeType = "application/json",
                    Text = JsonSerializer.Serialize(result.Value.Output!.Data, CapabilityJson.Options)
                }
            ]
        };
    }

    /// <summary>
    /// Prompts are reusable investigation templates. They are server-owned text: the value of
    /// shipping them here is that the phrasing that works with these tools lives next to the tools
    /// rather than being re-invented by every client.
    /// </summary>
    private static ValueTask<ListPromptsResult> ListPromptsAsync(
        RequestContext<ListPromptsRequestParams> context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(new ListPromptsResult
        {
            Prompts =
            [
                new Prompt
                {
                    Name = "investigate_incident",
                    Description = "Investigate why something failed for a customer, using the available tools.",
                    Arguments =
                    [
                        new PromptArgument { Name = "customer", Description = "Customer name or code.", Required = true },
                        new PromptArgument { Name = "symptom", Description = "What went wrong.", Required = true }
                    ]
                },
                new Prompt
                {
                    Name = "analyze_customer",
                    Description = "Summarise a customer, their recent orders and any open incidents.",
                    Arguments =
                    [
                        new PromptArgument { Name = "customer", Description = "Customer name or code.", Required = true }
                    ]
                }
            ]
        });

    private static ValueTask<GetPromptResult> GetPromptAsync(
        RequestContext<GetPromptRequestParams> context, CancellationToken cancellationToken)
    {
        var name = context.Params?.Name ?? string.Empty;
        var arguments = context.Params?.Arguments;

        string Argument(string key) =>
            arguments is not null && arguments.TryGetValue(key, out var value)
                ? value.ToString() ?? string.Empty
                : string.Empty;

        var text = name switch
        {
            "investigate_incident" =>
                $"""
                 Investigate this issue for {Argument("customer")}: {Argument("symptom")}

                 Use search_incidents to find related incidents, and get_customer to confirm the
                 account. Base every statement on what the tools return. If the tools do not
                 establish a cause, say the cause is undetermined and state what would settle it.
                 """,
            "analyze_customer" =>
                $"""
                 Summarise the account for {Argument("customer")}.

                 Use get_customer for the profile, get_customer_orders for recent orders, and
                 search_incidents for open issues. Report only what the tools return.
                 """,
            _ => throw new InvalidOperationException($"Unknown prompt '{name}'.")
        };

        return ValueTask.FromResult(new GetPromptResult
        {
            Messages = [new PromptMessage { Role = Role.User, Content = new TextContentBlock { Text = text } }]
        });
    }

    /// <summary>
    /// Establishes identity and tenant for an MCP request.
    ///
    /// The tenant is bound here, before any handler touches data, so that MCP requests are subject
    /// to the same query filters as HTTP ones rather than relying on each handler to remember.
    /// </summary>
    private static (CallerContext Caller, CapabilityRegistry Registry, IServiceProvider Services) Resolve<T>(
        RequestContext<T> context)
    {
        var services = context.Services
            ?? throw new InvalidOperationException("The MCP request has no service provider.");

        var httpContext = services.GetRequiredService<IHttpContextAccessor>().HttpContext
            ?? throw new InvalidOperationException("The MCP request has no HTTP context.");

        var environment = services.GetRequiredService<IHostEnvironment>();
        var caller = CallerContextResolver.Resolve(httpContext, environment);

        services.GetRequiredService<TenantProvider>().Assign(caller.TenantId);

        return (caller, services.GetRequiredService<CapabilityRegistry>(), services);
    }

    private static CallToolResult Failure(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }]
    };
}
