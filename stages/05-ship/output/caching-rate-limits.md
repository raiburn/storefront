# Ship: output caching and rate limiting

Spec → data (none) → API → web (tests only). Lesson: `learn/14-caching-rate-limits.md`.

## Checks
- API: build clean, 268 tests pass. Web: 76 pass, typecheck and lint clean.
- Local API: catalog cache (`Age` header) and the sign-in limit (429 on the 11th attempt) seen with curl.

## Open
- On Azure the per-IP limit depends on `X-Forwarded-For` (`ASPNETCORE_FORWARDEDHEADERS_ENABLED` is already in the Bicep). Check on the first deploy that two different visitors get separate counters.
- Lesson 14's exercise: a token-bucket limit on search.
