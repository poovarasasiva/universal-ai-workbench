using UniversalAIWorkbench.AI.Mcp;
using UniversalAIWorkbench.Api.Mcp;
using UniversalAIWorkbench.Application.Configuration;

namespace UniversalAIWorkbench.Api.Setup;

internal static class McpSetup
{
    /// <summary>External MCP tools (client), and our own MCP server when Features:Mcp is on.</summary>
    public static void AddWorkbenchMcp(this WebApplicationBuilder builder)
    {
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
    }
}
