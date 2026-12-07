# 03 · API

Build the endpoints and their integration tests.

## Inputs
- `../01-spec/output/<feature>.md`: rules and API sketch.
- `../02-data/output/<feature>.md`: what the database looks like now.
- `_config/conventions.md` (API section).

## Process
1. Write the tests first, from the spec's rules, in `tests/Storefront.Api.Tests/<Feature>Tests.cs`. One test per rule; error cases included.
2. Add DTOs (records) and a service class in a feature folder (`src/Storefront.Api/<Feature>/`). Business rules live in the service, not the controller.
3. Writes that touch several rows run in one transaction, through `db.Database.CreateExecutionStrategy()` (needed because of retry-on-failure).
4. Add a thin controller: validate input, call the service, map results to status codes (`ValidationProblem`, `NotFound`, `Conflict`).
5. Register the service in `Program.cs`.
6. Add to the lesson notes.

## Outputs
- Code and tests.
- `output/<feature>.md`: endpoints as built (with any change from the spec and why), test count, lesson notes.

## Check
- `dotnet test` passes; every rule in the spec has a test.
- `dotnet build -warnaserror` passes.
