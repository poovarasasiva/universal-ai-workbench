# Modules

A module is a self-contained slice of the platform: its own capabilities, its own permissions, its
own agents. It exists so that adapting AI Workbench to an organisation is a matter of adding
something rather than editing the product.

## The problem it solves

"The platform" and "the demo business domain" were the same codebase. Orders, customers and
incidents were **core** concerns:

- their permissions were constants in `Domain`,
- their capabilities were registered by name in the infrastructure extension method,
- their intents were values in a `RequestIntent` enum that an API endpoint switched on.

Adapting the platform to an organisation that has none of those things meant deleting parts of the
product and editing files in three projects to do it.

## What a module contributes

```csharp
public sealed class HrPolicyModule : IWorkbenchModule
{
    public string Name => "hr-policy";
    public string Description => "Looks up internal HR policies by topic.";

    public IReadOnlyCollection<PermissionDescriptor> Permissions =>
        [new("hr.policy.read", "Read internal HR policies.")];

    public IReadOnlyCollection<AgentDefinition> Agents => [ /* ... */ ];

    public void ConfigureServices(IServiceCollection services) =>
        services.AddScoped<ICapability, LookupHrPolicyCapability>();
}
```

That is the whole surface. A module names itself, declares what permissions it introduces, ships any
agents it needs, and registers its services.

## What a module deliberately cannot do

| It cannot | Because |
|---|---|
| Bypass the capability gate | Its capabilities are registered like any other and are authorized, policy-checked, approval-gated and audited by the same invoker that governs `cancel_order` |
| Grant itself permissions | It **declares** them; which roles hold them stays a deployment decision in configuration |
| Widen a limit | Workflow budgets and tool allow-lists are enforced by the engine |
| Attribute a permission to somebody else | Ownership is stamped by the platform from the module's own name, not read from the declaration |

The third column of that table is the point. A module is a way to add features, not a way around the
rules those features have to follow.

## Declaring is not granting

A module's permission exists the moment the module is installed. **Nobody holds it.**

```
16 permission(s) defined across the platform and 1 module(s).
```

Until a role is granted `hr.policy.read`, the capability is invisible to every caller — it does not
appear in `/api/capabilities` and cannot be invoked. Granting is configuration:

```json
{ "Identity": { "RolePermissions": { "Admin": [ "...", "hr.policy.read" ] } } }
```

This is deliberate. The alternative — a module that grants its own permission on installation — would
mean installing a module silently widened what people could do, which is exactly the property a
permission system exists to prevent.

## Unknown permissions fail startup

A capability declaring `oder.read` used to register perfectly happily and then refuse every caller
for ever, because no role grants a permission nobody has heard of. The symptom was a capability that
silently never ran, with no error anywhere, caused by a transposed letter.

`PermissionRegistry.Validate` runs at startup over every capability and workflow:

```
Unknown permissions were declared:
  - 'capability get_order_status' requires permission 'oder.read', which no module
    defines. Did you mean order.read, order.write?
```

The suggestion matters as much as the failure. This is nearly always a typo, and the correction is
usually one character away.

## The boundary is enforced, not described

A module references **Application and Domain, nothing else** — not Infrastructure, not AI, not the
API. And core references **no module at all**, so the platform still works with none installed.

Both are asserted by `LayeringTests` against the compiled assemblies rather than by reading project
files, because a project reference that nothing uses is harmless and one acquired transitively is
still a real dependency.

```csharp
Referenced(typeof(HrPolicyModule).Assembly)
    .Should().BeEquivalentTo(["UniversalAIWorkbench.Application", "UniversalAIWorkbench.Domain"]);
```

## The honest asterisk

Adding a module takes **one line** in the composition root naming it:

```csharp
// src/UniversalAIWorkbench.Api/Setup/ModuleCatalog.cs
public static IReadOnlyList<IWorkbenchModule> Available() => [new HrPolicyModule()];
```

A listed module can be switched off without a code change: `Modules:hr-policy:Enabled=false`.

That is a deliberate choice over assembly scanning, which would make the platform's surface depend
on whatever happened to be in the output directory — and the set of things a model can ask for
should not be decided by a build artefact.

So "zero core edits" is not literally true, and it is worth being precise about what is:

- **No platform logic changes.** Nothing in Application, AI or Infrastructure knows the module exists.
- **Two deployment decisions**: one line naming the module, and a configuration grant so somebody can
  use its permission.

Both are decisions a deployment should be making deliberately.

## Verified end to end

The sample module, against the running stack:

| Check | Result |
|---|---|
| Startup validation | `16 permission(s) ... 1 module(s)` |
| `lookup_hr_policy` in `/api/capabilities` | after the grant, yes |
| Invoked from chat | audit records `lookup_hr_policy → succeeded`, risk `Read` |
| Visible to a Viewer | no — the permission is not granted to that role |
| Core → module reference | none, asserted by test |

→ [Capabilities](./capabilities.md) · [Roles and permissions](../website/docs/roles-and-permissions.md)
