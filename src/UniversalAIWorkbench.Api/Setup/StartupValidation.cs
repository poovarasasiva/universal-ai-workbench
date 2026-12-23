using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Capabilities;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Modules;
using UniversalAIWorkbench.Application.Security;
using UniversalAIWorkbench.Application.Workflows;

namespace UniversalAIWorkbench.Api.Setup;

internal static class StartupValidation
{
    /// <summary>Fails startup on a permission nobody defines, and logs what was configured.</summary>
    public static void ValidateDeclarations(this WebApplication app)
    {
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
    }
}
