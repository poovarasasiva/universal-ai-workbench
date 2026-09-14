---
id: authentication
title: Authentication
sidebar_position: 10
---

# 👤 Authentication

<div class="in-one-line">
<strong>JWT bearer tokens</strong>, with one code path for local development and real deployments.
A laptop exercises the same authorization code a deployment does.
</div>

## Authentication vs authorization

| Concept | Question | Example |
|---|---|---|
| 👤 **Authentication** | **Who are you?** | "This token says you are `alice` at `acme`" |
| 🔑 **Authorization** | **What may you do?** | "`alice` is an Analyst, so she holds `order.write`" |
| 🏷️ **Role** | What *kind* of user? | Viewer, User, Support, Analyst, Admin |
| 🔓 **Permission** | What specific action? | `order.read`, `highrisk.execute` |

## The flow

```mermaid
flowchart TD
    U["👤 User"] --> L["Sign in"]
    L --> AU["🔐 Authentication<br/><small>issuer, audience, lifetime, signature</small>"]
    AU --> T["🎫 JWT<br/><small>tenant + roles as claims</small>"]
    T --> EX["Roles expand to permissions<br/><small>once, at the boundary</small>"]
    EX --> AZ["🔑 Authorization<br/><small>claim test per endpoint</small>"]
    AZ --> R["🔌 API / resource"]
```

## Two modes, one code path

| Mode | Issuer | Where |
|---|---|---|
| `LocalDevelopment` | A local endpoint signing HS256 with a symmetric key | **Development only** |
| `JwtBearer` | A real identity provider (Entra ID) via `Authority` and `Audience` | Everywhere else |

Claims parsing, tenant binding, permission expansion and every policy are the **same code** in
both. A bug in authorization shows up on a laptop rather than after a deployment.

:::danger Local mode is refused outside Development, at startup
```csharp
if (options.Mode == IdentityMode.LocalDevelopment && !environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "Identity:Mode is LocalDevelopment, which is only permitted in the Development "
        + "environment. Configure JwtBearer with a real Authority for this deployment.");
}
```
A deployment quietly accepting locally-signed tokens is the worst failure this system could have.
:::

<details>
<summary><strong>Why a development issuer instead of "skip auth locally"</strong></summary>

Because a bypass flag means the authorization code is **not exercised until deployment** — which is
when its bugs are most expensive.

Here, local development goes through real JWT validation: issuer, audience, lifetime and signature
all checked. The only difference is who holds the signing key.

It also makes RBAC *visible*: switching role on the sign-in screen genuinely changes what the
application can do, which is the fastest way to understand the permission model.

</details>

<details>
<summary><strong>Token validation, and why the clock skew is tight</strong></summary>

```csharp
new TokenValidationParameters
{
    ValidateIssuer = true,
    ValidateAudience = true,
    ValidateLifetime = true,
    ValidateIssuerSigningKey = true,
    ClockSkew = TimeSpan.FromSeconds(30),   // not the 5-minute default
    NameClaimType = ClaimTypes.NameIdentifier,
    RoleClaimType = ClaimTypes.Role
};
```

The default five minutes extends the window in which an **expired token still works**.

`WWW-Authenticate` is stripped from challenges, because the default tells a caller precisely *why*
their token was rejected.

</details>

<details>
<summary><strong>Roles become permissions once, at the boundary</strong></summary>

```csharp
foreach (var role in identity.FindAll(ClaimTypes.Role).Select(c => c.Value))
{
    if (options.RolePermissions.TryGetValue(role, out var permissions))
    {
        foreach (var permission in permissions) granted.Add(permission);
    }
}
```

So every authorization check is a simple claim test, with no role logic scattered through the
application. Permissions present directly in the token are honoured too, so an IdP capable of
fine-grained claims can bypass the role mapping entirely.

</details>

## 🖥️ The session in the browser

Stored in **`sessionStorage`** — per tab. That has consequences worth stating plainly:

| Behaviour | |
|---|---|
| A second tab starts **signed out** | ✅ Correct for a per-tab session, occasionally surprising |
| A refresh **restores** the session | ✅ If the token is still valid |
| Closing the tab **ends it** | ✅ |

<details>
<summary><strong>Expiry — and a real defect that lived here</strong></summary>

The API returns `expiresInSeconds`. The client stored it and never looked at it.

`expiresInSeconds` is measured from the **instant of issue**, so a token read back an hour later
still claimed a full hour remaining. The application rendered for someone whose session had already
ended, and they found out when an action came back 401.

Fixed by recording the **absolute** expiry:

```ts
private adopt(token: DevToken, expiresAt: number): void {
  this.token.set(token);
  this.expiresAtState.set(expiresAt);
  sessionStorage.setItem(STORAGE_KEY, JSON.stringify({ token, expiresAt }));
  this.scheduleExpiry(expiresAt);
}
```

An expired token is discarded on restore rather than adopted, and a session expiring while the tab
is open signs itself out. The 401 path stays as the safety net it should be — clocks drift, and the
server is the authority.

</details>

<details>
<summary><strong>Why signing out must navigate</strong></summary>

Clearing the token hides the shell, but **Angular runs guards on navigation, not when state
changes**. Without an explicit navigation the router stays on the protected route with the
component alive and its polling still running — signed out in name only.

Navigation lives inside `signOut()` rather than in each caller, because leaving it to callers is
exactly how both call sites came to be wrong.

Signing out also discards the conversation. `Conversation` is root-provided so a thread survives
visiting Knowledge — which also meant signing in as a different tenant showed the previous tenant's
transcript. It is keyed to tenant/user and discarded when that changes.

</details>

## ⚠️ Known weaknesses

Stated rather than hidden — these are the difference between this and a production deployment.

| Weakness | Impact | Fix |
|---|---|---|
| Token readable by XSS | Any injected script can read `sessionStorage` | httpOnly cookie + CSRF, or a backend-for-frontend |
| Sign-out does not invalidate server-side | JWTs are stateless; the token works until `exp` | Short lifetimes + refresh — free with a real IdP |
| No refresh token | A session simply ends after an hour | MSAL silent renewal against Entra |

**The first is the one to fix before real users.** The recommendation is Entra ID with MSAL rather
than extending the hand-rolled issuer — a development convenience should not grow into an
authentication system.

<details>
<summary><strong>Why this and not something else</strong></summary>

| Alternative | Verdict |
|---|---|
| **Session cookies** | More secure against XSS, and right for a same-origin app. Rejected because the API is also called by MCP clients and scripts, where a bearer token is the natural fit |
| **Hosted IdP locally** | Needs an account and network access, breaking "runs free, offline" |
| **No auth locally** | Leaves authorization untested until deployment |

</details>
