# ADR-016: Capabilities arrive as modules, and a module's permission is not a grant

Status: Accepted · Date: 2026-09-16

## Problem

The platform claims to be reusable across organisations, but every capability it offered was
compiled into the core. Adapting it to somebody else meant editing `UniversalAIWorkbench.Application`
and redeploying the product, which is not reuse - it is a fork with a friendlier name.

Two things had to be true at once, and they pull against each other:

1. An organisation must be able to add its own capabilities without touching the core.
2. A capability added that way must not be able to skip anything a built-in capability goes through.

The second is the harder one. The obvious design - a plug-in interface that hands the model a
function - is exactly the hole [ADR-014](./ADR-014-run-provenance-and-external-capabilities.md)
closed for external MCP tools: a callable path around `CapabilityInvoker`, with no permission check,
no tenant policy, no approval gate and no audit entry.

## Decision: a module is a project that registers capabilities, and nothing else

A module is an ordinary .NET project referencing `Application` only. It declares capabilities and
the permissions they require. It cannot reach `Infrastructure` or `Api`, and `LayeringTests` fails
the build if it tries.

Everything else is unchanged, and that is the point. A module's capability is registered in the same
registry, invoked through the same `CapabilityInvoker`, subject to the same tenant policy, the same
approval rules, the same argument-hash binding, the same truncation and the same audit trail. There
is no module-specific path through any of it, because a second path is a second thing to get wrong.

The sample module - HR policy lookup - exists to prove this rather than to be useful. It is a real
module in the repository, registered at startup, and it appears in `/api/capabilities` exactly the
way a built-in capability does.

### Why not a plug-in DLL loaded at runtime

Because it buys very little and costs a great deal. Loading arbitrary assemblies at runtime means
running code nobody reviewed, in the application process, with the application's database
connection - which the brief rules out for model-generated code and which is no safer when the code
arrives as a file instead. A module is a project reference: adding one is a build, and a build is a
review.

## Decision: declaring a permission does not grant it

Installing a module makes its permission *exist*. Nobody holds it.

```
16 permission(s) defined across the platform and 1 module(s).
```

Until a role is granted `hr.policy.read`, `lookup_hr_policy` is invisible to every caller - not
merely refused when invoked, but absent from the capability list the model is given, because a tool
a caller cannot use is a tool the model should not be offered.

This is the module equivalent of the rule the policy engine already follows: a tenant policy can
only subtract. A module arriving with its permission pre-granted would be a module that widens
access by being installed, and an installation that grants access is an installation nobody can
review honestly.

## Consequences

- Adapting the platform to an organisation is adding a project, not editing the core.
- A module cannot bypass the capability gate, because it never touches it - it registers, and the
  gate does the rest.
- A module cannot grant itself anything. Somebody with `admin.manage` grants the role afterwards,
  and that act is audited.
- The module boundary is enforced by a test rather than by convention, so the first violation fails
  the build rather than being discovered later as an architecture diagram that stopped being true.

## Verified

- `LayeringTests` fails when a module references `Infrastructure`.
- The HR-policy module's capability appears in `/api/capabilities` only after the grant, and is
  invoked from chat with `lookup_hr_policy → succeeded`, risk `Read`, in the audit trail.
- Startup reports the permission and module counts, which is how the two numbers above were checked
  rather than asserted.

See [docs/modules.md](../modules.md).
