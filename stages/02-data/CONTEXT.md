# 02 · Data

Build the database part of an approved spec with EF Core and SQL Server.

## Inputs
- `../01-spec/output/<feature>.md` (must have a "Decisions" section).
- `_config/conventions.md` (Data section).
- `src/Storefront.Api/Data/`: current entities, `StoreDbContext`, migrations.

## Process
1. Add or change entity classes in `Data/`.
2. Configure them in `StoreDbContext.OnModelCreating`: lengths, precision, indexes, unique keys, check constraints, delete behavior, concurrency tokens.
3. `dotnet ef migrations add <Name> -p src/Storefront.Api -o Data/Migrations`. Read the generated migration; when existing rows must move (e.g. a column becomes a table), add the SQL by hand in `Up` and the reverse in `Down`.
4. Update `SeedData` so a fresh database still has a useful sample.
5. Start the lesson notes for this feature: every new EF Core or C# concept, with file and line.

## Outputs
- Code and migration in `src/Storefront.Api/Data/`.
- `output/<feature>.md`: tables and columns added or changed, how old data was migrated, and lesson notes.

## Check
- `dotnet build -warnaserror` passes.
- The migration applies to a real SQL Server (`dotnet test` does this) and to the local database (`dotnet run`).
- `dotnet ef migrations has-pending-model-changes` reports no changes.
