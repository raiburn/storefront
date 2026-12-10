# Storefront: how work is done here

This repo uses **ICM (Interpretable Context Methodology)**: every feature moves through numbered stage folders. Each stage has a `CONTEXT.md` contract saying what it reads, what it does, what it writes and how the result is checked. A stage's `output/` is the next stage's input.

The code lives in `src/` (C# API), `tests/` (xUnit) and `web/` (React). The workflow lives in `stages/`.

## Routing: where to start

| Asked for | Go to |
| --- | --- |
| A new feature or a change in behavior | `stages/01-spec/CONTEXT.md` |
| A spec is approved, build the database part | `stages/02-data/CONTEXT.md` |
| Schema done, build the endpoints | `stages/03-api/CONTEXT.md` |
| Endpoints done, build the screens | `stages/04-web/CONTEXT.md` |
| Feature built, open the PR | `stages/05-ship/CONTEXT.md` |
| A bug fix with no behavior change | Skip to the stage that owns the code; still write its output note |

Check `stages/*/output/` first: a feature's latest note tells you which stage it reached.

## Human gates

Oscar approves at two points, and nothing moves past them without a yes in chat:
1. **After 01-spec**: the spec's open questions are answered.
2. **After 05-ship**: the PR and its lesson. PRs merge only when CI passes.

## Always

- Read `_config/conventions.md` before writing code.
- `references/` holds facts that don't change per feature: the domain glossary (including *almacén*), the Azure deployment (`azure.md`; `aws.md` is the earlier plan).
- **Teach.** Oscar is learning C# and .NET through this project. Every stage that writes C# adds to a lesson in `learn/`: explain the new concept with the exact file and line it appears in, compare it with the TypeScript he knows, and end with one small exercise. Explain new concepts in chat as you go, too.
- Tests run against a real SQL Server (Testcontainers), never an in-memory fake.
- No secrets in the repo. Local passwords live in `.env` and `dotnet user-secrets`; Azure ones in Key Vault, read through the app's managed identity.
