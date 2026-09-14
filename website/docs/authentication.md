---
id: authentication
title: Authentication
sidebar_position: 11
---

# 👤 Authentication

<div class="in-one-line">
<strong>The same authentication path runs in every environment.</strong> What changes between local
development and production is configuration — never the code.
</div>

<div class="takeaways">
<div class="takeaways-title">Read this if you only have 2 minutes</div>
<ol>
<li><b>JWT bearer tokens</b>, validated on every request.</li>
<li><b>One code path everywhere</b> — a bug in authorization shows up on a laptop, not after a deployment.</li>
<li><b>Development shortcuts are blocked outside development</b>, at startup, by throwing.</li>
<li><b>Roles become permissions once</b>, at the boundary — every later check is a simple claim test.</li>
<li><b>The session is per browser tab</b>, and expires on an absolute time the client records.</li>
</ol>
</div>

## Authentication vs authorization

| Concept | Question | Example |
|---|---|---|
| 👤 **Authentication** | **Who are you?** | This token says you are `alice` at `acme` |
| 🔑 **Authorization** | **What may you do?** | `alice` is an Analyst, so she holds `order.write` |
| 🏷️ **Role** | What *kind* of user? | Viewer · User · Support · Analyst · Admin |
| 🔓 **Permission** | What specific action? | `order.read`, `highrisk.execute` |

## The flow

```text
👤 User
    ↓
🔐 Sign in
    ↓
✅ Authentication        — signature, issuer, audience, expiry
    ↓
🎫 JWT                   — tenant + roles as claims
    ↓
🔄 Roles expand to permissions (once, at the boundary)
    ↓
🔑 Authorization         — claim test per endpoint
    ↓
🔌 API / resource
```

## Two modes, one code path

| Mode | Issuer | Used in |
|---|---|---|
| `LocalDevelopment` | A local endpoint signing with a symmetric key | **Development only** |
| `JwtBearer` | A real identity provider (Entra ID) via `Authority` and `Audience` | Every other environment |

Claims parsing, tenant binding, permission expansion and every policy are the **same code** in both.

:::danger Development shortcuts are blocked in production
**Development-only authentication is enabled only in development environments, and the application
refuses to start if it is configured anywhere else.**

```csharp
if (options.Mode == IdentityMode.LocalDevelopment && !environment.IsDevelopment())
{
    throw new InvalidOperationException(
        "Identity:Mode is LocalDevelopment, which is only permitted in the Development "
        + "environment. Configure JwtBearer with a real Authority for this deployment.");
}
```

A deployment quietly accepting locally-signed tokens is the worst failure this system could have,
so it fails at startup rather than serving requests.
:::

<details>
<summary><strong>Why a development issuer instead of "skip auth locally"</strong></summary>

A bypass flag means the authorization code is **not exercised until deployment** — which is when
its bugs are most expensive.

Here, local development goes through real JWT validation. The only difference is who holds the
signing key.

It also makes RBAC *visible*: switching role on the sign-in screen genuinely changes what the
application can do, which is the fastest way to understand the permission model.

</details>

## ✅ Token validation

```text
🎫 JWT arrives
    ↓
✓ Signature        — signed by a key we trust
✓ Issuer           — issued by who we expect
✓ Audience         — intended for this API
✓ Expiry           — still valid
✓ Clock skew       — 30 seconds, not the 5-minute default
    ↓
👤 Authenticated user
```

**Why the tight skew:** the default five minutes extends the window in which an **expired token
still works**.

`WWW-Authenticate` is stripped from challenges, because the default tells a caller precisely *why*
their token was rejected.

## 🔑 Permissions are resolved at the boundary

```text
Request
   ↓
Authentication        — who are you?
   ↓
Roles → permissions   — expanded once, here
   ↓
Authorization         — does this endpoint's permission appear in your claims?
   ↓
Business operation
```

```csharp
foreach (var role in identity.FindAll(ClaimTypes.Role).Select(c => c.Value))
{
    if (options.RolePermissions.TryGetValue(role, out var permissions))
    {
        foreach (var permission in permissions) granted.Add(permission);
    }
}
```

Every later check is a simple claim test, with **no role logic scattered through the application**.
Permissions present directly in the token are honoured too, so an identity provider capable of
fine-grained claims can bypass the role mapping entirely.

## 🖥️ The browser session

| Aspect | Behaviour |
|---|---|
| **Storage** | `sessionStorage` — scoped to one browser tab |
| **Expiry** | An **absolute** timestamp recorded at sign-in |
| **Refresh (page reload)** | Session restored, if the token is still valid |
| **Refresh (token renewal)** | ❌ Not implemented — the session simply ends |
| **A second tab** | Starts **signed out**. Correct for a per-tab session, occasionally surprising |
| **Expired token on restore** | Discarded, not adopted — you land on sign-in |
| **Expires while open** | Signs itself out at the boundary |
| **Sign out** | Clears the session and navigates away |
| **Closing the tab** | Ends the session |

### Why sign-out must navigate

> **Signing out is not only deleting a token. The UI must also leave the authenticated part of the
> application.**

```text
🚪 Sign out
    ↓
🗑️ Clear the session
    ↓
🧹 Clear authentication state
    ↓
➡️ Navigate to sign-in
```

**Angular runs guards on navigation, not when state changes.** Without an explicit navigation the
router stays on the protected route with the component alive and its polling still running — signed
out in name only.

Navigation lives inside `signOut()` rather than in each caller, because leaving it to callers is
exactly how both call sites came to be wrong.

<details>
<summary><strong>Expiry — a real defect that lived here</strong></summary>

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

The 401 path stays as the safety net it should be — clocks drift, and the server is the authority.

</details>

<details>
<summary><strong>Signing out also discards the conversation</strong></summary>

`Conversation` is root-provided so a thread survives visiting Knowledge — which also meant signing
in as a different tenant showed the **previous tenant's transcript**. It is keyed to tenant/user and
discarded when that changes.

</details>

## ⚠️ Known limitations

These are **compromises**, not design decisions — they are the difference between this and a
production deployment.

| Limitation | Impact | What would fix it |
|---|---|---|
| Token readable by XSS | Any injected script can read `sessionStorage` | httpOnly cookie + CSRF, or a backend-for-frontend |
| Sign-out does not invalidate server-side | JWTs are stateless; the token works until `exp` | Short lifetimes + refresh — free with a real IdP |
| No refresh token | A session simply ends after an hour | MSAL silent renewal against Entra |

**The first is the one to fix before real users.** The recommendation is Entra ID with MSAL rather
than extending the hand-rolled issuer — a development convenience should not grow into an
authentication system.

## ✅ Deliberate decisions

Not limitations — choices, with reasons.

| Decision | Why |
|---|---|
| **Bearer tokens, not session cookies** | Cookies are more XSS-resistant and right for a same-origin app — but this API is also called by MCP clients and scripts, where a bearer token is the natural fit |
| **A local issuer, not a hosted IdP locally** | A hosted IdP needs an account and network access, breaking "runs free, offline" |
| **Real validation locally** | "No auth locally" leaves authorization untested until deployment |
