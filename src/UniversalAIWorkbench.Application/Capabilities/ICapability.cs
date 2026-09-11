using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using UniversalAIWorkbench.Domain.Common;
using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Capabilities;

/// <summary>
/// A single thing the platform can do on behalf of a caller. Implementations contain ordinary
/// deterministic application code - they are reached only after the invoker has authorized the
/// call, so a handler never has to ask whether it is allowed to run.
/// </summary>
public interface ICapability
{
    CapabilityDescriptor Descriptor { get; }

    /// <summary>
    /// Executes with already-authorized arguments. The <paramref name="caller"/> is the
    /// authenticated identity; handlers must scope every query by <c>caller.TenantId</c> rather
    /// than by any tenant value found in the arguments.
    /// </summary>
    Task<Result<CapabilityOutput>> ExecuteAsync(
        JsonElement arguments, CallerContext caller, CancellationToken cancellationToken);
}

/// <param name="Data">Structured result returned to the model and to the workflow.</param>
/// <param name="Summary">Short human-readable line for the audit log and the UI timeline.</param>
public sealed record CapabilityOutput(object? Data, string Summary);

/// <summary>
/// Base class for capabilities with a typed argument model. Handles deserialization and
/// DataAnnotations validation so that every capability validates its input the same way, and a
/// malformed or hostile argument payload fails before any handler code runs.
/// </summary>
public abstract class Capability<TArguments> : ICapability
    where TArguments : class
{
    public abstract CapabilityDescriptor Descriptor { get; }

    public async Task<Result<CapabilityOutput>> ExecuteAsync(
        JsonElement arguments, CallerContext caller, CancellationToken cancellationToken)
    {
        TArguments? typed;

        try
        {
            typed = arguments.Deserialize(ArgumentTypeInfo);
        }
        catch (JsonException)
        {
            // Model-produced JSON is untrusted input like any other. A parse failure is a normal
            // outcome to report back, not an exception to propagate.
            return Error.Validation(
                $"{Descriptor.Name}.invalid_arguments",
                "The arguments were not valid for this capability.");
        }

        if (typed is null)
        {
            return Error.Validation($"{Descriptor.Name}.missing_arguments", "Arguments are required.");
        }

        var validationResults = new List<ValidationResult>();
        if (!Validator.TryValidateObject(typed, new ValidationContext(typed), validationResults, validateAllProperties: true))
        {
            var detail = string.Join("; ", validationResults.Select(result => result.ErrorMessage));
            return Error.Validation($"{Descriptor.Name}.invalid_arguments", detail);
        }

        return await HandleAsync(typed, caller, cancellationToken).ConfigureAwait(false);
    }

    protected abstract Task<Result<CapabilityOutput>> HandleAsync(
        TArguments arguments, CallerContext caller, CancellationToken cancellationToken);

    /// <summary>
    /// Type info for the argument model, resolved from the shared options.
    /// </summary>
    protected virtual JsonTypeInfo<TArguments> ArgumentTypeInfo =>
        (JsonTypeInfo<TArguments>)CapabilityJson.Options.GetTypeInfo(typeof(TArguments));
}

public static class CapabilityJson
{
    /// <summary>
    /// Serializer options shared by every capability.
    ///
    /// The resolver is set explicitly rather than left to be inferred. Without it, these options
    /// have no resolver until something happens to serialize through them first, and
    /// <c>GetTypeInfo</c> throws until that happens - so whether a capability worked depended on
    /// which entry point had run before it. That is exactly the kind of order dependence that
    /// looks fine until a second caller arrives.
    /// </summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };
}
