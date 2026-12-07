# API: accounts

## Built (as specified)
| Method | Path | Auth |
| --- | --- | --- |
| POST | `/api/auth/register` | none → 201 |
| POST | `/api/auth/login` | none |
| POST | `/api/auth/refresh` | `sf_refresh` cookie |
| POST | `/api/auth/logout` | cookie → 204 |
| GET | `/api/auth/me` | Bearer |
| GET | `/api/admin/users?search=&page=&pageSize=` | Admin |
| PUT / DELETE | `/api/admin/users/{id}/roles/admin` | Admin |

Files: `Accounts/` (JwtOptions, AccountDtos, TokenService, AccountService, AdminSeeder, AccountExceptionHandler), `Controllers/AuthController.cs`, `Controllers/AdminUsersController.cs`, wiring in `Program.cs`.

Changes from the spec: none in behavior. The first admin is created by `dotnet Storefront.Api.dll seed-admin` (and on startup in Development), never on a Lambda cold start.

## Tests
21 new in `AccountsTests.cs`, one per rule plus the cookie flags, JWT contents and a forged signature. 41 total. All test classes now share one SQL Server container (`[Collection("api")]`), so the suite still runs in ~3 s after the container starts.

## Local setup
`dotnet user-secrets` now also holds `Jwt:SigningKey`, `Admin:Email` (admin@storefront.local) and `Admin:Password` (random). See them with `dotnet user-secrets list -p src/Storefront.Api`.

## Lesson notes
- `AddIdentityCore` vs `AddIdentity`: Core skips Identity's cookie sign-in; we only want `UserManager` (hashing, lockout, roles).
- `UseAuthentication` (who are you: reads the Bearer token into `User`) must come before `UseAuthorization` (may you: checks `[Authorize]`). 401 = not authenticated, 403 = authenticated but not allowed.
- Options pattern: `AddOptions<JwtOptions>().BindConfiguration("Jwt").ValidateDataAnnotations().ValidateOnStart()`; classes ask for `IOptions<JwtOptions>`. A missing or short key fails at startup, not on the first sign-in.
- `MapInboundClaims = false` keeps JWT claim names (`sub`, `role`) instead of .NET's long URIs.
- **Record validation gotcha:** on a positional record, `[Required]` goes on the constructor parameter. Writing `[property: Required]` crashed every request with a 500 until we removed `property:`.
- **Lambda return-type inference:** a lambda with several `return (…)` tuples took its type from one of them and the others didn't match. A named record (`RotateOutcome`) fixed it and reads better.
- `IExceptionHandler`: one place turns `AccountException` into ProblemDetails, so services throw and controllers stay thin.
- Transactions + retry-on-failure: `CreateExecutionStrategy().ExecuteAsync(...)` wraps the refresh-token rotation.
- `ExecuteUpdateAsync`: an `UPDATE … WHERE` in one SQL statement, without loading rows.
- `RandomNumberGenerator.GetBytes` (secure randomness) and `SHA256.HashData`.
