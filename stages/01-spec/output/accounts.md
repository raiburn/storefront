# Spec: Accounts (sign up, sign in, roles)

Status: **approved 2026-12-07**.

## Goal
Customers can create an account and sign in; staff with the Admin role can use admin features (almacén first). Users live in SQL Server. The API stays stateless, so it keeps working on Lambda.

## Approach
- **ASP.NET Core Identity** stores users and roles in SQL Server through EF Core (`IdentityDbContext`). It gives us password hashing (PBKDF2), lockout after failed attempts, unique emails and role management, all battle-tested. We don't write any of that by hand.
- **JWT access tokens**: signing in returns a short-lived JWT (15 minutes) with the user id, email and roles. The API checks its signature on every request; no session is stored on the server. Matches the CV ("JWT authentication with customer and admin roles").
- **Refresh tokens**: a random token in an `HttpOnly`, `Secure`, `SameSite=Strict` cookie, valid 14 days, stored **hashed** in SQL Server and **rotated** on every use. JavaScript can't read it, so an XSS bug can't steal a long-lived login. Reusing an old (already rotated) refresh token revokes the whole chain, which catches stolen tokens.
- The React app keeps the access token **in memory only** (not localStorage) and calls `/refresh` on load and when a request gets 401.
- The JWT signing key comes from configuration: user-secrets locally, Secrets Manager on AWS.

## Rules (each becomes a test)
1. Register with email, password and name. The email must be unique (case-insensitive); a duplicate gets 409 without saying whether it's the password or the email that's wrong elsewhere.
2. Passwords need 8+ characters; Identity's defaults for digits/case/symbols are relaxed to length-only (NIST guidance: length beats complexity rules).
3. A new account has the **Customer** role. Nobody can give themselves Admin.
4. Sign in with a wrong email or password returns the same 401 message for both (no user enumeration).
5. After 5 failed sign-ins in a row the account is locked for 15 minutes (423 or 401 with a lockout message).
6. A request without a valid access token to a protected endpoint gets 401; with a token but without the role, 403.
7. `/refresh` with a valid cookie returns a new access token and a new refresh cookie; the old refresh token stops working.
8. Using a refresh token that was already rotated revokes every refresh token of that user (signs out everywhere).
9. `/logout` revokes the current refresh token and clears the cookie.
10. Admins can list users and grant or remove the Admin role; an admin can't remove their own Admin role (so there's always one).
11. The first Admin is created from configuration (`Admin:Email` + `Admin:Password`, only if no admin exists), so production never ships a default password.

## Data
- Identity tables (`AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, …) via `IdentityDbContext<AppUser>`; `StoreDbContext` becomes that.
- `AppUser : IdentityUser` adds `DisplayName`, `CreatedAt`.
- `RefreshToken` (Id, UserId, TokenHash unique, ExpiresAt, CreatedAt, RevokedAt, ReplacedById).
- Roles `Customer` and `Admin` seeded by the migration.

## API
| Method | Path | Auth | |
| --- | --- | --- | --- |
| POST | `/api/auth/register` | none | `{ email, password, displayName }` → 201 + access token + refresh cookie |
| POST | `/api/auth/login` | none | `{ email, password }` → access token + refresh cookie |
| POST | `/api/auth/refresh` | cookie | → new access token + rotated cookie |
| POST | `/api/auth/logout` | cookie | → 204, cookie cleared |
| GET | `/api/auth/me` | token | `{ id, email, displayName, roles }` |
| GET | `/api/admin/users?search=&page=` | Admin | users with roles |
| PUT | `/api/admin/users/{id}/roles/admin` / DELETE | Admin | grant / remove Admin |

## Screens (Stylhero)
- **Sign in** and **Create account**: `Card` with `Input`s (email, password with show/hide via `IconButton`), `Button` with loading state, `Alert` for errors.
- `AppBar` actions: "Sign in" when signed out; an account `Menu` (name, "Sign out", and "Admin" for admins) when signed in.
- **Admin › Users**: `Table` with search `Input`, `Badge` for roles, a `Switch` to grant/remove Admin, `Pagination`.

## Out of scope
Email confirmation and password reset (need an email service; comes with AWS SES later), social login, two-factor, profile editing.

## AWS note
Cookies need the web app and the API on the same site. In production CloudFront serves the React app and forwards `/api/*` to API Gateway, so both are one origin: no CORS, and `SameSite=Strict` works. Locally, Vite's proxy already makes them one origin. `references/aws.md` gets this update.

## Open questions (recommended answer first)
1. **Token design**: short JWT in memory + rotating refresh cookie (above)? Or simpler: one longer JWT (e.g. 7 days) in localStorage, no refresh tokens? → *Recommend the refresh-cookie design: it's what a senior interviewer will ask about, and it's safer.*
2. **Customers in this feature**: accounts for both customers and admins now, or admins only and customers with the cart/checkout? → *Recommend both now: the sign-up flow is the same work and checkout will need it.*

## C#/.NET this teaches
ASP.NET Core Identity (`UserManager`, `SignInManager`, `RoleManager`), authentication vs authorization middleware, `[Authorize(Roles = "Admin")]`, claims and `ClaimsPrincipal`, JWT creation and validation (`JwtBearer`), the options pattern (`IOptions<JwtOptions>` bound from configuration), cookies, cryptographic randomness and hashing (`RandomNumberGenerator`, `SHA256`), generic base classes (`IdentityDbContext<AppUser>`), `TimeProvider` for testable time.

## Decisions
Answered by Oscar on 2026-12-07:
1. **JWT + rotating refresh cookie**, as designed above.
2. **Customers and admins** both get accounts in this feature.

Clarified while building (no change in scope):
- Rule 5: a locked account gets the *same* 401 message as a wrong password ("Wrong email or password, or too many attempts"), because a distinct "locked" message would reveal that the email has an account.
- Rule 8 gets a grace window: a token rotated less than 30 s ago is rejected without revoking anything, because two tabs (or React StrictMode in development) refreshing at the same moment is normal. Replays after that still sign out everywhere.
- An Admin role removed from someone stays in their current access token until it expires (at most 15 minutes). Accepted trade-off of stateless JWTs.
