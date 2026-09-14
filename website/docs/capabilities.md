---
id: capabilities
title: Capabilities
sidebar_position: 10
---

# Capabilities

A capability is the only way anything happens. It is a C# class with a name, a description, a JSON
schema, a required permission, and a risk level.

## Defining one

```csharp
public sealed class GetOrderStatusCapability : ICapability
{
    public CapabilityDescriptor Descriptor => new()
    {
        Name = "get_order_status",
        Description = "Looks up one order by its order code, returning status, dates and totals. "
                    + "Use when the caller names a specific order. Not for searching by customer.",
        RequiredPermission = Permissions.OrderRead,
        Risk = RiskLevel.Read,
        ExposeViaMcp = true,
        InputSchema = /* JSON schema */,
    };

    public async Task<Result<object>> ExecuteAsync(JsonElement arguments, CallerContext caller, …)
}
```

Five things carry weight here:

**The name** is what the model asks for, and what appears in the audit trail.

**The description is a prompt.** It is the only thing telling the model when to reach for this and
when not to — so saying what it is *not* for is as valuable as saying what it is for.

**`RequiredPermission`** should be the narrowest that fits.

**`Risk`** decides whether approval is needed. `HighRiskWrite` and `Critical` pause automatically;
nobody has to remember to add a check.

**`ExposeViaMcp`** is opt-in. `cancel_order` is deliberately not exposed: an external MCP client
is a different trust context from a signed-in user in the product.

## Risk levels

| Level | Meaning | Approval |
|---|---|---|
| `Read` | Reads data, changes nothing | No |
| `LowRiskWrite` | Writes, but nothing costly to undo | No |
| `HighRiskWrite` | Hard to reverse | **Yes** |
| `Critical` | Consequential and effectively irreversible | **Yes** |

In the UI these are shown as a phrase, a colour and a four-segment severity bar — three redundant
signals, so the scale survives colour-blind vision. `HighRiskWrite` in a table cell was a type name
that had leaked into an interface: not a phrase anyone says, and four similar-length words give the
eye nothing to compare in the one column where difference matters most.

## Computed fields, and why they exist

A capability should return facts the caller needs, not raw material for arithmetic.

`get_order_status` originally returned three ISO-8601 timestamps and left the subtraction to the
model. Asked "how many days did this order take?", a 1.5B model produced a paragraph of correct
facts with no number in it — twice, differently.

```csharp
/// Calendar days, not elapsed hours: the gap between the 21st and the 27th is six days whatever
/// time of day each happened.
public int? DaysFromOrderToDelivery =>
    DeliveredAt is null ? null
        : DateOnly.FromDateTime(DeliveredAt.Value.UtcDateTime).DayNumber
          - DateOnly.FromDateTime(PlacedAt.UtcDateTime).DayNumber;
```

Three lessons generalise:

- **Do the arithmetic in code.** A model that has the number will use it; a model that must derive
  it may not.
- **Normalise offsets to UTC first**, or the same instant in two time zones gives two answers.
- **Same-day delivery returns 0, not null.** Zero is an answer; null reads as unknown.

And the description must name the computed fields, because a field the model does not know about is
a field it cannot use.

## Administration

The Capabilities screen shows every registered capability with what it needs and what the tenant
has decided. Everything there can only take access away — see
[Authorization](./authorization.md).

Changes save immediately rather than behind a Save button. A permission screen with unsaved state
is one where somebody flips a switch, walks away, and believes a capability is off when it is still
on.

Updates are optimistic but reverted from the server's response rather than assumed, because the
server may reject what was asked for — and a screen claiming a capability is disabled while it
still runs is the worst outcome available.

## The business capabilities

| Capability | Risk | Permission | MCP |
|---|---|---|---|
| `get_order_status` | Read | `order.read` | yes |
| `search_orders` | Read | `order.read` | yes |
| `get_customer` | Read | `customer.read` | yes |
| `search_customers` | Read | `customer.read` | yes |
| `search_incidents` | Read | `incident.read` | yes |
| `create_incident` | LowRiskWrite | `incident.write` | yes |
| `fetch_page` | Read | `research.read` | no |
| `cancel_order` | **HighRiskWrite** | `order.write` | **no** |

`fetch_page` is the one that reaches the internet, and it is defended in three layers — see
[Security](./security.md).
