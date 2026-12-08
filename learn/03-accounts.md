# Lesson 3 · Accounts: Identity, JWT, and the options pattern

The accounts feature is where ASP.NET Core stops looking like Express. Open the files as you read.

## 1. Inheritance and generics: `IdentityDbContext<AppUser>`
`Data/StoreDbContext.cs` now says:

```csharp
public class StoreDbContext(...) : IdentityDbContext<AppUser>(options)
```

`: Base(...)` is `extends Base` and calls the base constructor in one go. `IdentityDbContext<AppUser>` is a **generic class**, like `class Repo<T>` in TS: Identity's table setup is written once, and `<AppUser>` tells it which user class to map. That's how we got `AspNetUsers`, `AspNetRoles` and the rest with no code.

`AppUser : IdentityUser` (`Data/Identity.cs`) inherits ~15 properties (`Email`, `PasswordHash`, `LockoutEnd`, `AccessFailedCount`…) and adds `DisplayName`.

`override void OnModelCreating` must call `base.OnModelCreating(b)` first. In TS terms, it's `super.onModelCreating(b)`. Forget it and Identity's tables are never configured.

**The name clash we hit:** inside `StoreDbContext`, `Roles.Customer` failed to compile. The base class already has a property `Roles` (the roles table), and C# looks up names in the class and its bases *before* the namespace. Renaming our constants class to `AppRoles` fixed it.

## 2. Authentication vs authorization
In `Program.cs`, order matters:

```csharp
app.UseAuthentication(); // who are you?   reads "Authorization: Bearer <jwt>", validates it, fills HttpContext.User
app.UseAuthorization();  // may you?       checks [Authorize] on the endpoint
```

- No or bad token on an `[Authorize]` endpoint → **401 Unauthorized** (really "unauthenticated").
- Good token, wrong role (`[Authorize(Roles = AppRoles.Admin)]` on `AdminUsersController`) → **403 Forbidden**.

`User` in a controller is a `ClaimsPrincipal`: the claims from the token. `User.FindFirstValue("sub")` is the user id.

## 3. What a JWT is, and why it fits Lambda
Open `Accounts/TokenService.cs`, `CreateAccessToken`. A JWT is three base64url parts: header (`{"alg":"HS256"}`), payload (claims: `sub`, `email`, `role`, `exp`…) and a signature: HMAC-SHA256 of the first two parts with our secret key.

The server doesn't store sessions. On each request it recomputes the signature; if someone edits the payload (say, adds `"role":"Admin"`), the signature no longer matches and the request is rejected. The test `Protected_endpoints_need_a_valid_token` forges one to prove it. No session store means any Lambda instance can check any token.

The price: a JWT can't be taken back. That's why it lives **15 minutes**, and why removing someone's Admin role takes up to 15 minutes to bite (written down in the spec's decisions).

## 4. Refresh tokens: the security design
A 15-minute login would be annoying, so there's a second token:

| | Access token (JWT) | Refresh token |
| --- | --- | --- |
| Lives | 15 min | 14 days |
| Stored in browser | JS memory only | `HttpOnly` cookie JS can't read |
| Stored on server | nowhere | **SHA-256 hash** in `RefreshTokens` |
| Sent | every API call (`Authorization` header) | only to `/api/auth/*` (cookie `Path`) |

- **Hashing:** like passwords, a leaked database shouldn't hand out logins. `TokenService.Hash` uses `SHA256.HashData`. (Passwords use Identity's slow PBKDF2 instead; refresh tokens are 32 random bytes, so a fast hash is enough.)
- **Rotation:** every `/refresh` revokes the token used and issues a new one.
- **Reuse detection:** if a token that was *already rotated* shows up again, someone copied it. We revoke every token of that user (`Replaying_an_old_refresh_token_signs_out_everywhere`).
- **The race we found:** React StrictMode runs effects twice in development, and two tabs opening at once do the same thing: two refreshes with the same cookie. Without care, that looks like a replay and signs the user out. Two fixes: the browser shares one in-flight refresh (`refreshSession()` in `web/src/auth/session.ts`), and the server ignores reuse within 30 seconds of rotation (`RefreshReuseGraceSeconds`).

## 5. The options pattern
`Accounts/JwtOptions.cs` is a plain class with validation attributes. `Program.cs`:

```csharp
builder.Services.AddOptions<JwtOptions>()
    .BindConfiguration("Jwt")      // appsettings / user-secrets / env vars → properties
    .ValidateDataAnnotations()     // [Required, MinLength(32)] on SigningKey
    .ValidateOnStart();            // fail at startup, not on the first sign-in
```

Then any class asks for `IOptions<JwtOptions>` in its constructor. On Lambda, `Jwt__SigningKey` (env var) fills `SigningKey`. TS twin: a zod schema parsing `process.env` at boot.

## 6. Records and validation attributes: a gotcha
```csharp
public record RegisterRequest([Required, EmailAddress] string Email, ...);
```

On a positional record, the attributes go on the **constructor parameter**. Our first version wrote `[property: Required]` (targeting the generated property), and ASP.NET Core threw on *every* request: a 500 instead of a 400. The test `Register_rejects_bad_input` caught it, and the log said exactly why.

## 7. Exceptions as control flow, done right
`AccountService` throws `AccountException(409, "...")` for rule violations. `AccountExceptionHandler : IExceptionHandler` turns that into a ProblemDetails response in one place, so controllers stay three lines long. Unknown exceptions still fall through to the generic 500 handler. (Since lesson 4 this lives in `Common/AppExceptionHandler.cs` and handles every feature's exceptions.)

## 8. Transactions with retries
`EnableRetryOnFailure()` (lesson 2) retries failed SQL. But if a *transaction* fails halfway, retrying only the last statement would be wrong. So rotation runs inside:

```csharp
var strategy = db.Database.CreateExecutionStrategy();
return await strategy.ExecuteAsync(async () =>
{
    await using var tx = await db.Database.BeginTransactionAsync(ct);
    ... // read, insert new token, revoke old
    await tx.CommitAsync(ct);
});
```

The whole lambda is retried as a unit. `await using` disposes the transaction at the end of the block; if `CommitAsync` was never reached, disposing **rolls back**. TS twin: `try { … commit } finally { release }`.

## 9. Small C# features you'll see
- `?? throw new …`: `FindByIdAsync(id) ?? throw new AccountException(404, …)`, which means "this value or fail".
- `is { } raw`: pattern that checks not-null and names the value: `if (Request.Cookies["sf_refresh"] is { } raw)`.
- `e.Code is "DuplicateEmail" or "DuplicateUserName"`: pattern combinators, nicer than `==` twice.
- `ExecuteUpdateAsync`: one SQL `UPDATE … WHERE` without loading rows (used to revoke tokens).
- `const` vs `static readonly`: `AppRoles.Admin` is `const` because attributes (`[Authorize(Roles = AppRoles.Admin)]`) only accept compile-time constants.

## Exercise
Add `GET /api/auth/sessions`: the signed-in user's active refresh tokens (created, expires), newest first.
1. A record `SessionDto(int Id, DateTime CreatedAt, DateTime ExpiresAt)`.
2. A method in `AccountService` that queries `db.RefreshTokens` for the user id where `RevokedAt == null && ExpiresAt > now`, projected with `Select`.
3. An `[Authorize]` action in `AuthController` that reads the user id from the `sub` claim.
4. A test: register, refresh twice, expect exactly one active session.

Bonus question (answer in chat): why must you never return `TokenHash` in that DTO, even though it's only a hash?
