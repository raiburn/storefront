# Lesson 11: Fixing package security advisories

Code: `src/Storefront.Api/Storefront.Api.csproj`, `dotnet-tools.json`. Stage note: `stages/03-api/output/package-advisories.md`.

## 1. Where the warning comes from
On restore, NuGet checks every package, including the ones your packages bring in, against the GitHub Advisory Database. It's the .NET version of `npm audit`, except it runs on every restore. The warning code tells you the severity:

| Code | Severity |
|---|---|
| NU1901 | low |
| NU1902 | moderate |
| NU1903 | high |
| NU1904 | critical |

To see them all in one list:

```
dotnet list package --vulnerable --include-transitive
```

Without `--include-transitive` you only see packages the `.csproj` names, which would have hidden the high-severity one here.

In this repo the warnings are errors: CI builds with `dotnet build -warnaserror` (`.github/workflows/ci.yml`). The day an advisory is published, every open PR goes red, even ones that didn't touch packages. PR #9 failed that way on 2026-12-11. That's the point: nothing merges on top of a known vulnerability.

## 2. Direct and transitive
- **Direct:** `Microsoft.AspNetCore.Identity.EntityFrameworkCore` is a `<PackageReference>` in our csproj. To fix it, raise the version: 10.0.15 → 10.0.16.
- **Transitive:** we never asked for `Microsoft.Bcl.Cryptography`. To find out who did:

```
dotnet nuget why src/Storefront.Api Microsoft.Bcl.Cryptography
```

That prints the path JwtBearer → System.IdentityModel.Tokens.Jwt → Microsoft.IdentityModel.Tokens → Bcl.Cryptography 10.0.2. It's the same question `npm why` or `pnpm why` answers.

## 3. Why a direct reference fixes a transitive one
NuGet picks one version of each package for the whole project:
- **A dependency's version is a minimum.** "10.0.2" in IdentityModel's package means "10.0.2 or higher".
- **Nearest wins.** If the project itself names a version, that one is used.

So adding this line to the csproj (see the comment above it there) makes every path use 10.0.16:

```xml
<PackageReference Include="Microsoft.Bcl.Cryptography" Version="10.0.16" />
```

In npm you'd write this in `overrides` (or `resolutions` in Yarn). NuGet has no separate section for it; a direct reference is the override. Because it's a minimum, raising a version is safe. NuGet refuses to go *below* a minimum and reports NU1605, "detected package downgrade".

## 4. Keep the family on one version
ASP.NET Core, EF Core and the Microsoft.Extensions packages ship together: 10.0.16 of one is built and tested against 10.0.16 of the others. That's why this fix bumped all of them, not only the flagged one. The `dotnet-ef` tool in `dotnet-tools.json` follows too: `rollForward: false` pins it, and an older tool against newer EF packages can fail in odd ways.

## 5. Patch, not major
10.0.15 → 10.0.16 is a patch release: security and bug fixes, no breaking changes. .NET 11 packages exist, but moving to them is a framework upgrade with its own spec. Running the full test suite after the bump is what lets us call it "no behaviour change" (213 passed).

## Exercise
Run `dotnet nuget why src/Storefront.Api Microsoft.IdentityModel.Logging`. Which of our direct packages brings it in, by how many paths, and which version is chosen? Then remove the Bcl.Cryptography line from the csproj, run `dotnet restore` and read the NU1903 warning that comes back. Put the line back afterwards.
