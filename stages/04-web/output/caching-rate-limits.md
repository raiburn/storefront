# Web: output caching and rate limiting

API: `../../03-api/output/caching-rate-limits.md`. Next stage: `05-ship`.

**No component changes.** Sign-in, sign-up and checkout already show a ProblemDetails `title` in their danger `Alert`, so the 429's "Too many attempts. Try again in N seconds." appears as it is.

Tests: 2 new, both proving the 429 message appears: sign-in in `auth/auth.test.tsx`, checkout in `orders/orders.test.tsx`. **76 web tests pass**; `tsc -b` and `oxlint` are clean.
