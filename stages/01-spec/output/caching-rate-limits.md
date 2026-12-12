# Spec: output caching and rate limiting

Status: **approved 2026-12-12**.

## Goal
Two protections ASP.NET Core has built in, and that interviews ask about:
1. **Output caching on the catalog.** Everyone browsing asks for the same category list and the same product pages, and each request runs the same SQL. With caching, the API keeps the finished response in memory for a short time and answers repeat requests without touching the database. On Azure's free database, that also saves the monthly allowance.
2. **Rate limiting** where abuse is cheap and costly to us:
   - **sign-in and sign-up:** password guessing from one address across many accounts (Identity's lockout only protects each account on its own);
   - **placing orders:** "card testing", where bots check stolen card numbers by placing small orders. Stripe charges for every attempt and can close the account over it.

## Rules (each becomes a test)
### Caching
1. `GET /api/categories`, `GET /api/products` (each different query string separately) and `GET /api/products/{slug}` are answered from the cache for **60 seconds** after the first request (see question 1).
2. Signed-in shoppers get the cached responses too (see question 2). The catalog is the same for everyone, so a `Bearer` token doesn't need its own copy.
3. An admin change to the catalog **evicts the cached catalog at once**: product, variant and category create, edit and retire. Stock changes (orders, receipts) don't; up to 60 seconds of stale "in stock" is acceptable, because checkout re-checks the real stock in its transaction.
4. Only `200` responses are cached. A 404 for a missing product isn't, so a product that is added becomes visible at once.
5. Nothing personal is cached: the cart, orders, admin pages and `/api/auth/*` never are.

### Rate limiting
6. **Sign-in and sign-up:** at most **10 requests per minute per IP address**. The 11th is a `429 Too Many Requests` with a `Retry-After` header (seconds) and a ProblemDetails body.
7. **Placing an order** (`POST /api/orders`): at most **5 per minute per signed-in customer**, whatever their IP. 3-D Secure's second call counts too, so a normal 3DS checkout uses 2.
8. The Stripe webhook is never limited: Stripe sends bursts, and a 429 would only make it retry.
9. On Azure the client's IP comes from `X-Forwarded-For`, which App Service sets and the app already trusts (`ASPNETCORE_FORWARDEDHEADERS_ENABLED`). Locally it's the connection's address.
10. The limits are configuration (`RateLimits:*`), checked at startup. Tests use high limits everywhere, and low ones only in the rate-limit tests.
11. The web app shows the 429 message on the sign-in, sign-up and checkout pages: "Too many attempts. Try again in N seconds."

## Data
None.

## API
No new endpoints. Behaviour added:
- the cached GETs above;
- `429` on `/api/auth/login`, `/api/auth/register` and `POST /api/orders`.

Inside:
- `Common/Caching.cs`: a custom `IOutputCachePolicy` that caches even with an `Authorization` header, and the `catalog` tag.
- `Common/RateLimits.cs`: options and the two policies.
- `AdminCatalogService` evicts the tag after each successful write.

## Screens
- **Sign in, sign up, checkout:** the 429's message in the existing danger `Alert`. No new components.

## Out of scope
- A shared cache (Redis) for several servers. F1 is one instance, and Azure Cache for Redis isn't free.
- Browser and CDN caching (`Cache-Control` on API responses).
- Rate limits on every endpoint (a global limiter; question 3).
- CAPTCHA.

## Open questions (recommended answer first)
1. **How fresh the catalog must be.**
   - *Recommended:* **60 seconds, and evicted at once by admin edits.** Edits show at once, and stock is at most a minute behind (checkout re-checks it).
   - *Alternative:* no time limit, evicted only by edits **and** by every stock change. Always fresh, but every order empties the cache, and it means touching inventory and checkout code.
2. **Signed-in shoppers and the cache.**
   - *Recommended:* **cache for everyone** with a custom policy. ASP.NET Core's default policy skips any request with an `Authorization` header, which would mean signed-in shoppers never get a cached response. Writing the policy is the interesting part.
   - *Alternative:* the default policy: anonymous visitors only.
3. **A global limit too?**
   - *Recommended:* **no, only the two targeted limits.** A global limit protects against floods, but on F1 the platform's own limits come first, and a limit that's too low breaks the shop for people behind one office or mobile-carrier IP.
   - *Alternative:* also 300 requests per minute per IP for the whole API.

## C#/.NET this teaches
- **Output caching:**
  - `AddOutputCache` and `[OutputCache(PolicyName = …)]`;
  - what the default policy refuses to cache, and why;
  - writing an `IOutputCachePolicy`;
  - cache keys that vary by query;
  - tags and `IOutputCacheStore.EvictByTagAsync`.
- **Rate limiting:**
  - `AddRateLimiter`;
  - fixed window vs sliding window vs token bucket;
  - partitioned limiters (per IP, per user);
  - `OnRejected` for a custom 429;
  - `[EnableRateLimiting]` and `[DisableRateLimiting]`.
- **The middleware order** and why it matters: forwarded headers → … → rate limiter → output cache → endpoints.
- **Caching vs consistency:** what may be stale, and why checkout doesn't trust the cache.

## Decisions
Answered by Oscar on 2026-12-12:
1. **60 seconds, and evicted at once by admin catalog edits** (stock changes don't evict).
2. **Cache for everyone,** signed in or not, with a custom policy.
3. **No global limit**; only sign-in/sign-up per IP and placing orders per customer.

## Change after building
Refresh was in rule 6 at first. The phone-width browser check showed every page load calls it, so ten page loads a minute signed a person out (and an office sharing one IP would share those ten). It needs an unguessable HttpOnly cookie, so a limit protected nothing. It's no longer limited.
