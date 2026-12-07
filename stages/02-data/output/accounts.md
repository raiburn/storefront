# Data: accounts

## Changed
- `StoreDbContext` now inherits `IdentityDbContext<AppUser>` instead of `DbContext`, and calls `base.OnModelCreating` first so Identity configures its tables.
- New `Data/Identity.cs`: `AppUser : IdentityUser` (+ `DisplayName`, `CreatedAt`), `AppRoles` constants, `RefreshToken`.

## Migration `Accounts`
Tables: `AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetUserLogins`, `AspNetUserTokens`, `AspNetRoleClaims` (Identity's standard set) and `RefreshTokens`:
- `TokenHash` `nchar(64)`, unique: SHA-256 as hex. The raw token only ever exists in the cookie.
- Index on `UserId`; cascade delete with the user.
- Roles `Customer` and `Admin` inserted by the migration with fixed ids (`HasData`), so every database has them and the migration never changes on regeneration.

No existing data moves: the catalog tables are untouched.

## Lesson notes
- **Inheritance and generics**: `IdentityDbContext<AppUser>` is a generic base class; `<AppUser>` tells it which user class to map. Like `class Store extends Base<AppUser>` in TS.
- **Member lookup**: inside `StoreDbContext`, the name `Roles` resolves to the inherited `DbSet<IdentityRole> Roles` property before the static class `Roles` in the namespace. C# looks in the class and its base classes first. That's why the constants class is named `AppRoles`.
- **`HasData`**: seed rows that belong to the schema (roles). Not for sample data (that's `SeedData`), because every change to `HasData` produces a migration.
- `IsFixedLength()` → `nchar` instead of `nvarchar`, since a hex SHA-256 is always 64 characters.
