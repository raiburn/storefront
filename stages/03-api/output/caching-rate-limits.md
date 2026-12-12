# API: output caching and rate limiting

Spec: `../01-spec/output/caching-rate-limits.md`. Next stage: `04-web`.

## What changed
- **`Common/Caching.cs`:**
  - `CachingOptions` (`Caching:CatalogSeconds`, 60; 0 is off).
  - `CatalogCachePolicy`: GET/HEAD for anyone, signed in or not; every query key in the cache key; request locking; the `catalog` tag; only 200s without `Set-Cookie` are stored.
  - `[EvictsCatalogCache]`: a result filter that evicts the tag after a successful admin write.
- **`Common/RateLimits.cs`:**
  - `RateLimitOptions` (`AuthPerMinute` 10, `OrdersPerMinute` 5).
  - Two fixed-window partitioned policies: `auth` per IP, `orders` per user.
  - `OnRejected` writes `Retry-After` and a ProblemDetails "Too many attempts. Try again in N seconds."
- **Controllers:**
  - `[OutputCache(PolicyName = "catalog")]` on `CatalogController`;
  - `[EvictsCatalogCache]` on the admin products and categories controllers;
  - `[EnableRateLimiting]` on register, login and refresh, and on `POST /api/orders`;
  - `[DisableRateLimiting]` on the Stripe webhook.
- **`Program.cs`:** options, `AddOutputCache`, `AddStorefrontRateLimits()`, then `UseRateLimiter()` and `UseOutputCache()` after authorization.
- **`tests/ApiFactory.cs`:** cache off and limits at 100 000 for the shared host.

## Changes from the spec
- Eviction is a **result filter on the admin controllers**, not code in `AdminCatalogService` (the spec said the service). Every write endpoint gets it with one attribute, and a failed write never evicts.

## Tests
- `CachingTests.cs`, 6 tests:
  - served from cache;
  - signed-in shoppers share the copy;
  - query strings are cached separately;
  - an admin edit evicts at once;
  - a 404 isn't cached;
  - the cart is never cached.
- `RateLimitTests.cs`, 5 tests:
  - the 429 with `Retry-After` and its message;
  - sign-up, sign-in and refresh share one allowance;
  - other endpoints aren't limited;
  - orders are limited per customer, declines included;
  - the webhook is never limited.
- Total: **268 API tests pass**.

## Checked against the local API
- `GET /api/products?search=canvas` twice: the second answer has `Age: 0`, so it came from the cache.
- 11 wrong sign-ins: ten 401s, then a 429 with `Retry-After: 60` and the title above.

## Lesson notes
`learn/14-caching-rate-limits.md`.
