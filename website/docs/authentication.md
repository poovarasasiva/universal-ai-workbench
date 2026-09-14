---
id: authentication
title: Authentication
sidebar_position: 7
---

# Authentication

**JWT bearer tokens**, one pipeline for both local development and a real deployment.

## Two modes, one code path

`Identity:Mode` selects who signs the token. Nothing else differs:

| Mode | Issuer | Where |
|---|---|---|
| `LocalDevelopment` | A local endpoint signing HS256 with a symmetric key | Development only |
| `JwtBearer` | A real identity provider — Entra ID — via `Authority` and `Audience` | Everywhere else |

Claims parsing, tenant binding, permission expansion and every authorization policy are the **same
code** in both. That is the point: a bug in authorization shows up on a laptop rather than after a
deployment.

The local mode is refused outside Development, **at startup**:

```csharp
if (options.Mode == IdentityMode.LocalDevelopment && !environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "Identity:Mode is LocalDevelopment, which is only permitted in the Development "
        + "environment. Configure JwtBearer with a real Authority for this deployment.");
}
```

A deployment quietly accepting locally-signed tokens is the worst failure this system could have,
so it fails loudly and immediately instead.

## Why a development issuer at all

Because the alternative is a bypass. A "skip auth in development" flag means the authorization code
is not exercised until deployment, which is when its bugs are most expensive.

Here, local development goes through real JWT validation — issuer, audience, lifetime and signature
all checked. The only difference from production is who holds the signing key. It also makes RBAC
*visible*: switching role in the sign-in screen genuinely changes what the application can do, which
is the fastest way to understand the permission model.

## Validation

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

The tight clock skew is deliberate: the default five minutes extends the window in which an expired
token still works.

The `WWW-Authenticate` header is removed from challenges, because the default tells a caller
precisely *why* their token was rejected.

## Roles become permissions at the boundary

Once, when the token is validated — not at each check:

```csharp
foreach (var role in identity.FindAll(ClaimTypes.Role).Select(c => c.Value))
{
    if (options.RolePermissions.TryGetValue(role, out var permissions))
    {
        foreach (var permission in permissions) granted.Add(permission);
    }
}
```

So an authorization check is a simple claim test with no role logic scattered through the
application. Permissions present directly in the token are honoured too, so an identity provider
capable of issuing fine-grained claims can bypass the role mapping entirely.

## The session in the browser

Stored in **`sessionStorage`**, per tab.

That choice has consequences worth stating plainly:

- A **second tab starts signed out**. Correct for a per-tab session, and occasionally surprising.
- A **refresh restores** the session, if the token is still valid.
- **Closing the tab ends it.**

### Expiry, and a defect that lived here

The API returns `expiresInSeconds`. The client stored it and never looked at it, which caused two
real problems.

`expiresInSeconds` is measured from the instant of issue, so a token read back from storage an hour
later still claimed a full hour remaining. The application rendered for someone whose session had
already ended, and they found out when an action they had just taken came back 401.

Both are fixed by recording the **absolute** expiry:

```ts
private adopt(token: DevToken, expiresAt: number): void {
  this.token.set(token);
  this.expiresAtState.set(expiresAt);
  sessionStorage.setItem(STORAGE_KEY, JSON.stringify({ token, expiresAt }));
  this.scheduleExpiry(expiresAt);
}
```

An expired token is discarded on restore rather than adopted, and a session that expires while the
tab is open signs itself out at the boundary instead of waiting for a request to discover it. The
401 path remains as the safety net it should be — clocks drift, and the server is the authority.

### Signing out must navigate

Clearing the token hides the shell, but **Angular runs guards on navigation, not when state
changes**. Without an explicit navigation the router stays on the protected route with the
component alive and its polling still running — signed out in name only.

Navigation therefore lives inside `signOut()` rather than in each caller, because leaving it to
callers is exactly how both call sites came to be wrong.

Signing out also discards the conversation. `Conversation` is root-provided so the thread survives
visiting Knowledge; that also meant signing in as a different tenant showed the previous tenant's
transcript. It is keyed to tenant/user and discarded when that changes.

## Known weaknesses

Stated rather than hidden, because they are the difference between this and a production
deployment.

| Weakness | Impact | What would fix it |
|---|---|---|
| Token readable by XSS | Any injected script can read `sessionStorage` | httpOnly cookie plus CSRF protection, or a backend-for-frontend |
| Sign-out does not invalidate server-side | JWTs are stateless; the token works until `exp` | Short lifetimes plus refresh — free with a real IdP |
| No refresh token | A session simply ends after an hour | MSAL silent renewal against Entra |

The first is the one to fix before real users. The recommendation is Entra ID with MSAL rather than
extending the hand-rolled issuer — a development convenience should not grow into an authentication
system.

## Why this and not something else

| Alternative | Verdict |
|---|---|
| **Session cookies** | More secure against XSS, and the right answer for a same-origin app. Rejected here because the API is also called by MCP clients and scripts, where a bearer token is the natural fit |
| **OAuth with a hosted IdP locally** | Would need an account and network access, breaking "runs free, offline" |
| **No auth locally** | Leaves the authorization code untested until deployment |
