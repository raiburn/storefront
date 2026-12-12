# Lesson 14: Output caching and rate limiting

Code:
- `src/Storefront.Api/Common/Caching.cs`
- `src/Storefront.Api/Common/RateLimits.cs`
- `src/Storefront.Api/Program.cs` (lines 51 and 170-171)

Tests: `tests/Storefront.Api.Tests/CachingTests.cs`, `RateLimitTests.cs`. Spec: `stages/01-spec/output/caching-rate-limits.md`.

## Part 1: output caching

### 1. What it is
Output caching keeps a **finished HTTP response** in the server's memory and answers the next identical request with it, without running the controller or the SQL. It's switched on in three places:
- `Program.cs:51` registers it, with our policy: `AddOutputCache(o => o.AddPolicy(CatalogCachePolicy.Name, new CatalogCachePolicy()))`;
- `Program.cs:171` adds the middleware: `app.UseOutputCache()`;
- `CatalogController.cs:14` puts `[OutputCache(PolicyName = CatalogCachePolicy.Name)]` on the class, so every catalog action is cached.

A cached response has an `Age` header (seconds since it was stored). Try `curl -i localhost:5080/api/categories` twice.

In Node you'd reach for `apicache` or a CDN rule. The idea is the same; here it's built into the framework.

### 2. Why we wrote our own policy
`IOutputCachePolicy` has three hooks:
- **`CacheRequestAsync`:** before the endpoint. May this request be served from cache or stored? What's the key? How long?
- **`ServeFromCacheAsync`:** when a cached copy is found.
- **`ServeResponseAsync`:** after the endpoint, before storing. Is *this* response worth keeping?

ASP.NET Core's **default** policy refuses any request with an `Authorization` header. That's the safe choice, because most authenticated responses are personal (your cart, your orders). But a signed-in shopper sees exactly the same catalog as a guest. With the default, every signed-in visit would skip the cache.

`CatalogCachePolicy` (`Caching.cs:24`) turns caching on for GET/HEAD whoever asks. The comment on the class says the important part: use it **only** where the response is the same for everyone. Put it on `/api/orders` and one customer would see another's orders.

### 3. The cache key, and locking
- `QueryKeys = "*"` (line 42): `?search=jacket` and `?search=boots` are different entries. Without it, a filtered list could be answered with an unfiltered one.
- `AllowLocking = true` (line 40): when 50 people ask for an uncached page at the same instant, one request runs and the other 49 wait for its result. Without it, all 50 hit SQL at once, the "cache stampede".

### 4. What's never stored
`ServeResponseAsync` (line 54) refuses anything but a plain 200 with no `Set-Cookie`:
- **A 404 isn't kept.** "Product not found" for 60 seconds would hide a product that was just added (test `A_404_isnt_cached_so_a_new_product_shows_at_once`).
- **A cookie is someone's.** Replaying it to the next visitor would hand them that session.

### 5. Tags and eviction
Every catalog response gets the tag `catalog` (line 44). When an admin saves a product, variant or category, `[EvictsCatalogCache]` (`Caching.cs:66`, on both admin catalog controllers) calls:

```csharp
await store.EvictByTagAsync(CatalogCachePolicy.Tag, ct);
```

That drops every catalog entry at once, whatever its key. It's a **result filter**, so it runs only after the action produced a result. If the write fails, the action throws, the filter never runs, and the cache stays.

Stock changes don't evict, on purpose: the list may say "in stock" for up to 60 seconds after the last one sold. That's fine because **checkout never trusts the cache**. It reserves stock in a transaction against the real table (lesson 06). That's the general rule: cache what's shown, never what's decided.

### 6. Reading options in a policy
Policies are created in `AddOutputCache(...)`, while the app is still being configured, before DI exists. So `CatalogCachePolicy` can't take `IOptions<CachingOptions>` in its constructor, and reads it per request instead (line 32: `context.HttpContext.RequestServices`). It's the same problem as a singleton needing a scoped service (lesson 13), with the same kind of answer: resolve it when you need it.

## Part 2: rate limiting

### 7. The two policies
`RateLimits.cs`:
- **`auth`** (line 39): 10 requests a minute **per IP address**, on sign-in and sign-up. Identity's lockout already stops guessing one account's password. This stops one machine trying one common password on thousands of accounts.
  - **Not on refresh.** It was at first, and the browser check caught it: every page load calls refresh to restore the session, so the eleventh page in a minute showed "Sign in". A limit should protect something guessable, and the refresh token is a random value in an HttpOnly cookie. A limit that only hurts real users is a bug.
- **`orders`** (line 45): 5 orders a minute **per signed-in customer**, on `POST /api/orders`. This stops "card testing": bots place small orders to find which stolen cards work. They rotate IPs but need an account, so the account is the key. Declines count too (test `Placing_orders_is_limited_per_customer`), because a run of declines is exactly what card testing looks like.

Each is a **partitioned** limiter: `RateLimitPartition.GetFixedWindowLimiter(key, …)` keeps one counter per key (`ip:1.2.3.4`, `user:abc`).

They're applied with attributes: `[EnableRateLimiting(RateLimits.Auth)]` (`AuthController.cs:18`). `[DisableRateLimiting]` on the Stripe webhook (`StripeWebhookController.cs:18`) makes sure a future global limit can't block Stripe.

### 8. Fixed window, sliding window, token bucket
.NET ships four limiters:

| | How it counts | Good for |
|---|---|---|
| **Fixed window** (ours) | N per clock window; resets at the window's end | Simple limits on rare actions |
| **Sliding window** | N per window, but the window moves in segments | Avoiding a double burst at the boundary |
| **Token bucket** | Tokens refill at a steady rate; each request spends one | Allowing short bursts, steady average |
| **Concurrency** | N requests *at the same time* | Protecting a slow resource |

A fixed window lets up to 2N through across a boundary (N at 0:59, N at 1:00). For sign-in and orders that's acceptable. An interview answer that names the trade-off beats one that names only the algorithm.

`QueueLimit = 0` (line 77): over the limit is refused at once. A queue would hold the request open until the next window, which an attacker would happily use.

### 9. A useful 429
`OnRejected` (line 50) writes:
- **`Retry-After`:** seconds until the window resets, from the lease's metadata (`MetadataName.RetryAfter`, line 53);
- **a ProblemDetails body:** its `title` is "Too many attempts. Try again in N seconds."

The web app already shows a ProblemDetails `title` on sign-in, sign-up and checkout, so no React changes were needed; two web tests prove it.

### 10. Middleware order
`Program.cs:170-171`:

```csharp
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();   // needs User: the orders limit is per customer
app.UseOutputCache();
```

Middleware runs in the order it's added. The rate limiter must come **after authentication**, or `HttpContext.User` is empty and every customer shares the anonymous counter.

### 11. Behind a proxy: which IP?
On Azure, requests reach the app through App Service's front end. `Connection.RemoteIpAddress` would be the proxy's address, and *everyone* would share one counter.

`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` (set in `deploy/azure/main.bicep`) makes ASP.NET Core read `X-Forwarded-For` instead. It takes the **last** address in that header, the one App Service itself added, not one a client could forge at the start of the header.

### 12. Testing with separate hosts
The shared test factory sets the limits to 100 000 and the cache to 0 seconds. Otherwise:
- every test, all from the TestServer's single "unknown" IP, would trip the sign-in limit;
- tests that change products straight in the database would read stale cached lists.

`CachingTests` and `RateLimitTests` start their own host with `WithWebHostBuilder(...UseSetting(...))`. Each host has its own cache and its own counters, so tests don't leak into each other.

## Exercise
Add a third rate-limit policy, `search`: 60 requests a minute per IP on `GET /api/products`, but as a **token bucket**:
- `RateLimitPartition.GetTokenBucketLimiter`;
- `TokenLimit = 20`, `TokensPerPeriod = 1`, `ReplenishmentPeriod = 1 second`;
- `QueueLimit = 0`.

Put `[EnableRateLimiting("search")]` on the `Products` action only. Then write the test: in a host with the policy on, 20 requests in a row succeed and the 21st is a 429.

Question: the catalog is output-cached, and `UseRateLimiter` runs before `UseOutputCache`. Does a request answered from the cache still spend a token? Check the order in `Program.cs` and explain.
