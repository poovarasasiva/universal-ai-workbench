using UniversalAIWorkbench.Domain.Security;

namespace UniversalAIWorkbench.Application.Security;

/// <summary>One permission this deployment knows about.</summary>
/// <param name="Name">The string a capability declares and a role is granted.</param>
/// <param name="Description">What holding it lets someone do. Shown to operators.</param>
/// <param name="Module">
/// Which module contributed it, or null for a platform permission. The answer to "why does this
/// deployment have an <c>hr.policy.read</c> permission" should be a module name, not a guess.
/// </param>
public sealed record PermissionDescriptor(string Name, string Description, string? Module = null);

/// <summary>
/// Somewhere permissions come from.
///
/// Core contributes the platform's own; each module contributes its own. The interface exists so a
/// module can add a permission without editing a file in core - which is the difference between a
/// platform somebody else can extend and a product they have to fork.
/// </summary>
public interface IPermissionSource
{
    IReadOnlyCollection<PermissionDescriptor> Permissions { get; }
}

/// <summary>
/// The permissions the platform itself defines.
///
/// These stay as compile-time constants in <see cref="Permissions"/> and are merely described here.
/// The alternative - replacing all 80-odd references with string lookups - would trade a typo that
/// fails the build for one that fails at runtime, which is the wrong direction for the strings that
/// decide who may do what.
///
/// What the registry adds is the thing constants cannot do: knowing the *set*, so an unknown
/// permission can be caught at startup and a module can contribute one.
/// </summary>
public sealed class CorePermissions : IPermissionSource
{
    public IReadOnlyCollection<PermissionDescriptor> Permissions { get; } =
    [
        new(Domain.Security.Permissions.WorkflowExecute, "Start workflow runs."),
        new(Domain.Security.Permissions.KnowledgeRead, "Ask questions of the knowledge base."),
        new(Domain.Security.Permissions.DocumentRead, "Read indexed documents."),
        new(Domain.Security.Permissions.DocumentWrite, "Upload and index documents."),
        new(Domain.Security.Permissions.CustomerRead, "Read customers."),
        new(Domain.Security.Permissions.CustomerWrite, "Change customers."),
        new(Domain.Security.Permissions.OrderRead, "Read orders."),
        new(Domain.Security.Permissions.OrderWrite, "Request a change to an order."),
        new(Domain.Security.Permissions.IncidentRead, "Read incidents."),
        new(Domain.Security.Permissions.IncidentWrite, "Record incidents."),
        new(Domain.Security.Permissions.ResearchExecute,
            "Search the web and fetch pages. Costs money per call and carries this deployment's network position."),
        new(Domain.Security.Permissions.CodeExecute,
            "Run a model-written program in the sandbox."),
        new(Domain.Security.Permissions.MemoryWrite,
            "Let the platform remember facts and preferences between conversations."),
        new(Domain.Security.Permissions.HighRiskExecute, "Approve a high-risk action."),
        new(Domain.Security.Permissions.AdminManage, "Capability policy, audit and platform settings.")
    ];
}

/// <summary>
/// Every permission this deployment knows about, from core and from modules.
///
/// Its job is to make an unknown permission impossible to ship. A capability declaring
/// <c>oder.read</c> used to register perfectly happily and then refuse every caller for ever,
/// because no role grants a permission nobody has heard of - a capability that silently never runs,
/// with no error anywhere, caused by a transposed letter.
///
/// Validated once at startup rather than per call. A permission set that is wrong is wrong for the
/// life of the process, and finding out at boot is the difference between a failed deployment and a
/// capability that quietly does nothing.
/// </summary>
public sealed class PermissionRegistry
{
    private readonly IReadOnlyDictionary<string, PermissionDescriptor> _permissions;

    public PermissionRegistry(IEnumerable<IPermissionSource> sources)
    {
        var map = new Dictionary<string, PermissionDescriptor>(StringComparer.Ordinal);

        foreach (var permission in sources.SelectMany(source => source.Permissions))
        {
            if (!map.TryAdd(permission.Name, permission))
            {
                var existing = map[permission.Name];

                // Two modules claiming one permission name is ambiguous in the direction that
                // matters: granting it would grant both, and neither author intended the other's.
                throw new InvalidOperationException(
                    $"Permission '{permission.Name}' is declared twice: by "
                    + $"{Describe(existing.Module)} and by {Describe(permission.Module)}. "
                    + "Permission names must be unique across core and every module.");
            }
        }

        _permissions = map;
    }

    public IReadOnlyCollection<PermissionDescriptor> All => _permissions.Values.ToList();

    public bool IsKnown(string permission) => _permissions.ContainsKey(permission);

    /// <summary>
    /// Fails startup if anything declares a permission nobody defines.
    ///
    /// The message names the declaring thing, the unknown permission, and the closest known ones -
    /// because this is nearly always a typo, and the correction is usually one character away.
    /// Listing the whole set would be right and unreadable; the near misses are what help.
    /// </summary>
    public void Validate(IEnumerable<(string Declarer, string Permission)> declarations)
    {
        var unknown = declarations
            .Where(declaration => !IsKnown(declaration.Permission))
            .ToList();

        if (unknown.Count == 0)
        {
            return;
        }

        var problems = unknown.Select(declaration =>
            $"'{declaration.Declarer}' requires permission '{declaration.Permission}', which no "
            + $"module defines.{Suggest(declaration.Permission)}");

        throw new InvalidOperationException(
            "Unknown permissions were declared:" + Environment.NewLine
            + string.Join(Environment.NewLine, problems.Select(problem => "  - " + problem)));
    }

    private string Suggest(string permission)
    {
        // Same prefix before the dot, or the same verb after it. Cheap, and it catches the two
        // shapes of mistake people actually make: a misspelled subject and a wrong verb.
        var parts = permission.Split('.', 2);

        var near = _permissions.Keys
            .Where(known =>
            {
                var candidate = known.Split('.', 2);

                return candidate.Length == 2 && parts.Length == 2
                    && (candidate[0] == parts[0] || candidate[1] == parts[1]);
            })
            .Order(StringComparer.Ordinal)
            .Take(3)
            .ToList();

        return near.Count == 0 ? string.Empty : $" Did you mean {string.Join(", ", near)}?";
    }

    private static string Describe(string? module) => module is null ? "the platform" : $"module '{module}'";
}
