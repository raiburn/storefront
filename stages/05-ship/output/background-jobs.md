# Ship: background jobs

Spec → data (no changes) → API. No screens. Lesson: `learn/13-background-jobs.md`.

## Checks
- `dotnet build -warnaserror`: clean. `dotnet test`: 257 passed.
- Local run: the first pass ran 10 s after startup against the dev database with no errors (lock, cleanup, refund query, release).

## Open
- On Azure F1 the job sleeps when the app does (no `alwaysOn`); noted in `references/azure.md`.
- Other cleanups (expired refresh tokens: lesson 13's exercise; old `StripeEvents` rows) can follow the same pattern.
