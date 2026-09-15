namespace UniversalAIWorkbench.Application.Persistence;

/// <summary>
/// Supplies the tenant for the current unit of work. Implemented at the API edge from the
/// authenticated identity, so the data layer cannot be pointed at another tenant by a request body.
///
/// Declared in Application rather than Infrastructure because it is a port, and a port declared by
/// its adapter is not a port. It sat next to the DbContext, which meant the only way to substitute a
/// tenant source was to reference the persistence project - so Application depended on the thing it
/// was supposed to be independent of, and a second adapter could not be written without it.
/// </summary>
public interface ITenantProvider
{
    /// <summary>Null in system contexts (migrations, background seeding) where no tenant applies.</summary>
    string? TenantId { get; }
}
