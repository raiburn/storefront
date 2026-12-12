# API: package security advisories

A fix with no behaviour change, so it skips 01-spec and 02-data (CLAUDE.md, "A bug fix with no behavior change"). Lesson: `learn/11-package-advisories.md`.

## What was wrong
`dotnet list package --vulnerable --include-transitive` reported:

| Package | Was | How it got in | Advisory |
|---|---|---|---|
| Microsoft.AspNetCore.Identity.EntityFrameworkCore | 10.0.15 | direct | GHSA-47j5-f64q-w7xc (moderate) |
| Microsoft.Extensions.Identity.Core | 10.0.15 | through Identity EF | GHSA-47j5-f64q-w7xc (moderate), GHSA-fq9x-gv3c-8fxr (high) |
| Microsoft.Bcl.Cryptography | 10.0.2 | JwtBearer → System.IdentityModel.Tokens.Jwt 8.19.2 → Microsoft.IdentityModel.Tokens | GHSA-jhxf-6qff-p2jg (high) |

## What changed
- **`src/Storefront.Api/Storefront.Api.csproj`, `tests/Storefront.Api.Tests/Storefront.Api.Tests.csproj`:** every 10.0.15 package moves to 10.0.16, the latest patch, so the ASP.NET Core and EF Core packages stay on one version.
- **`src/Storefront.Api/Storefront.Api.csproj`:** a direct reference to `Microsoft.Bcl.Cryptography` 10.0.16, with a comment saying why. Even the newest Microsoft.IdentityModel.Tokens (8.25.0) still asks for 10.0.2, so a bump alone can't fix it. The test project gets the pin through its project reference.
- **`dotnet-tools.json`:** dotnet-ef 10.0.16, so it matches the runtime packages.

## Checks
- `dotnet list package --vulnerable --include-transitive`: no vulnerable packages in either project.
- `dotnet build -warnaserror`: 0 errors. `dotnet test`: 213 passed.

## Open items
- Drop the Bcl.Cryptography pin once Microsoft.IdentityModel depends on a fixed version (`dotnet nuget why src/Storefront.Api Microsoft.Bcl.Cryptography` shows it).
- CI already fails on advisories: `dotnet build -warnaserror` turns NU1902/NU1903 into errors. That's how this surfaced in CI. PR #9 failed with them on 2026-12-11 even though `main` was green before the advisories were published. So a new advisory can turn any open PR red overnight, and the fix is a PR like this one.
