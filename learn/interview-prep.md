# Interview prep: questions Storefront lets you answer with real code

Lessons 01–14 teach the concepts; this page turns them into interview answers. Each question has:
- **Say:** the answer in about 30 seconds, as talking points, not a script;
- **Show:** where it is in Storefront, so you can open the file in a screen share;
- **Follow-ups:** what a good interviewer asks next, with the answer.

Line numbers are from `main` on 2026-12-12. They drift as code changes, so search for the quoted code if a line moved.

How to study it: read a question, answer it out loud without looking, then open **Show** and check. Do one section a day.

---

## 0. The two-minute pitch
"Tell me about a project you built."

> Storefront is an e-commerce store I built in C# with ASP.NET Core 10, EF Core and SQL Server, with a React and TypeScript front end. Shoppers browse a catalog, keep a cart as guests or signed in, and pay with Stripe, including 3-D Secure. Admins manage products, stock across several warehouses, and orders through shipping and cancellation.
>
> What I'm proudest of is the correctness work: stock can't be oversold, because the reservation is one conditional UPDATE; a retried checkout can't charge twice, because of idempotency keys at every layer; and Stripe webhooks are signed, de-duplicated and safe to receive out of order.
>
> It has about 270 integration tests that run against a real SQL Server in Docker, and Stripe's official mock server runs in CI. It deploys to Azure with no passwords anywhere: managed identity, Key Vault, and GitHub signing in with OIDC.

Have numbers ready:
- 269 API tests and 76 web tests;
- 14 lessons;
- 14 merged PRs, each with CI green before merge.

---

## 1. Correctness under concurrency

### Q: Two people buy the last item at the same moment. What happens?
**Say:**
- The reservation isn't "read the stock, check it, write it back". That has a gap between the read and the write where both shoppers see 1 available.
- It's **one conditional UPDATE**: `Reserved = Reserved + qty WHERE OnHand - Reserved >= qty`. SQL Server locks the row for the update, so the second UPDATE sees the first one's change, matches zero rows, and we return 409 "sold out".
- A check constraint (`Reserved <= OnHand`) backs it up, so even a bug elsewhere can't oversell.

**Show:**
- `src/Storefront.Api/Orders/OrderService.cs:96-99`, the conditional `ExecuteUpdateAsync`;
- `src/Storefront.Api/Data/StoreDbContext.cs:118`, `CK_InventoryLevels_Reserved`.

**Follow-ups:**
- *"Why not a transaction with SERIALIZABLE?"* It works, but it holds range locks longer and deadlocks more. The conditional update locks one row for one statement.
- *"Why not optimistic concurrency with rowversion?"* We use that elsewhere (next question). For a hot counter like stock, retrying on every conflict is wasteful; a conditional update never conflicts, it just says no.

### Q: How do you stop two admins overwriting each other's edits?
**Say:**
- Optimistic concurrency. Products, variants, inventory levels and orders have a SQL Server `rowversion` column.
- EF adds `WHERE RowVersion = @original` to the UPDATE. If someone changed the row since we read it, the UPDATE matches nothing and EF throws `DbUpdateConcurrencyException`, which we turn into a 409 "changed at the same moment, reload".
- In the admin product editor, the version travels to the browser and back as a token, so it works across requests, not just inside one.

**Show:**
- `StoreDbContext.cs:184`, `IsRowVersion()` on orders;
- `OrderService.cs:391`, the catch that becomes a 409;
- lesson 08 for the version token in the product editor.

**Follow-up:** *"Pessimistic vs optimistic?"* Optimistic when conflicts are rare and you can tell the user to reload. Pessimistic (`UPDLOCK`) when a conflict would waste expensive work.

### Q: Could shipping two orders at once deadlock?
**Say:**
- Each shipment updates several inventory rows. If order A locks row 1 then row 2, while order B locks row 2 then row 1, they deadlock.
- So every writer walks the lines in the **same order** (by line number), which makes a cycle impossible.

**Show:** `OrderService.cs:259`, the comment "always the same order, so two writers can't deadlock".

---

## 2. Idempotency and retries

### Q: The user double-clicks "Place order", or the network drops and the browser retries. Do they pay twice?
**Say:** No, there's a key at every layer.
1. **The browser** sends an `Idempotency-Key` header, a new key per attempt.
2. **The database** has a unique index on (customer, key). Two requests with the same key: the second insert fails with a duplicate-key error, we catch it and return the first order with 200 instead of 201.
3. **Stripe** gets our key too, so even if our server retries the charge, Stripe returns the same charge.

**Show:**
- `OrdersController.cs:41` reads the header;
- `StoreDbContext.cs`: the `(UserId, IdempotencyKey)` unique index on `Orders`;
- `OrderService.cs:133-137` catches the unique violation;
- `StripePaymentGateway.cs`: `Options(request.IdempotencyKey)` on every call.

**Follow-up:** *"Why catch the duplicate instead of checking first?"* Check-then-insert has a race: two requests both check, both see nothing, both insert. The unique index is the only check the database makes atomic.

### Q: You charge the card, then your database commit fails. Now what?
**Say:**
- You can't put Stripe inside a SQL transaction. So it's a **compensating action**: if the charge succeeded and the order didn't commit, we refund straight away, then fail the request.
- The refund has its own idempotency key (`refund:{paymentId}`), so running it twice is safe.
- If the server crashes between charge and commit, the compensating refund never runs. That gap is covered by the webhook: Stripe tells us about a payment no order has, and the background job refunds it after 15 minutes.

**Show:**
- `OrderService.cs:164-168`, the compensating refund;
- `Payments/StripeWebhookService.cs`, `PaymentSucceededAsync`;
- `Jobs/MaintenanceService.cs`, `ResolveUnmatchedPaymentsAsync`.

**Follow-up:** *"Isn't that a saga?"* Yes, a small one: a local transaction plus a compensating step, with reconciliation as the safety net. Naming the safety net is what shows you thought about crashes, not just exceptions.

### Q: What does "at least once" delivery mean for your webhook handler?
**Say:**
- Stripe retries anything but a 2xx, for days, so the same event can arrive twice, even at the same moment.
- The handler's first write is the event id into `StripeEvents`, whose primary key is that id, in the same transaction as the changes.
- A second copy blocks on that key, then fails with duplicate key, and we answer 200 "duplicate". The test fires four copies at once and checks that the stock moved once.

**Show:**
- `Payments/StripeWebhookService.cs:47-53`;
- `tests/Storefront.Api.Tests/StripeWebhookTests.cs:104`.

---

## 3. Transactions and EF Core

### Q: How do you use transactions with EF Core's retry-on-failure?
**Say:**
- `EnableRetryOnFailure` retries transient SQL errors (Azure SQL waking up, failovers). But a retry can't replay half of *your* transaction, so EF refuses a manual `BeginTransaction` unless it runs inside `CreateExecutionStrategy().ExecuteAsync(...)`. Then the whole block, transaction included, is what gets retried.
- That's also why each block starts with `ChangeTracker.Clear()`: a retry must start from a clean slate.

**Show:**
- `Program.cs:36`, `EnableRetryOnFailure()`;
- `OrderService.cs:83-88`, the strategy and transaction pattern used everywhere.

### Q: How do you keep EF queries fast?
**Say:**
- **Project with `Select`** into DTOs, so SQL fetches only the columns the page needs, with no tracking.
- **`ExecuteUpdate` and `ExecuteDelete`** for set-based writes: one SQL statement, no loading entities.
- **Indexes for each query**, including filtered ones: a unique index on `PaymentId` that ignores NULLs, and a "work queue" index holding only unresolved rows.
- **`AsSplitQuery`** when including several collections, to avoid a cartesian explosion.

**Show:**
- `Catalog/CatalogService.cs:50`, a projection;
- `Jobs/MaintenanceService.cs`, `ExecuteDeleteAsync`;
- `StoreDbContext.cs:180` and `:259`, the filtered indexes;
- `OrderService.cs`, `LoadAsync` with `AsSplitQuery()`.

**Follow-up:** *"N+1?"* Projections and `Include` avoid it. I'd spot it in the EF log, where the Development environment prints every SQL statement.

### Q: Where do your business rules live: the code or the database?
**Say:**
- Both, on purpose.
- **The service** enforces rules with good error messages.
- **The database** enforces the invariants that must never break, whatever code runs: check constraints (stock ≥ 0, order totals add up, a shipped order has a ship date), unique indexes (slugs, SKUs, one cart per customer), foreign keys with chosen delete behaviour.
- A bug or a hand-written SQL fix can get past the service, but not past a constraint.

**Show:** `StoreDbContext.cs`: `HasCheckConstraint` calls; lesson 04.

---

## 4. Security

### Q: How does authentication work?
**Say:**
- ASP.NET Core Identity for accounts: hashed passwords, and a lockout after 5 failures for 15 minutes.
- A **15-minute JWT access token** kept in memory, never in localStorage, so an XSS bug can't steal a long-lived login.
- A **refresh token** in an `HttpOnly`, `Secure`, `SameSite=Strict` cookie scoped to `/api/auth`. It's rotated on every use, and the database stores only its SHA-256 hash.
- **Reuse detection:** if an already-rotated refresh token comes back, someone is replaying a stolen token, so every session of that user is revoked. A 30-second grace period stops two tabs refreshing at once from tripping it.

**Show:**
- `Program.cs:81-82`, the lockout;
- `Controllers/AuthController.cs:75-84`, the cookie options;
- `Accounts/TokenService.cs:68-100`, rotation and reuse detection;
- `TokenService.cs:137`, the hash.

**Follow-up:** *"Why not just a session cookie?"* That's fine too, for a single server-rendered app. JWTs let the API stay stateless for the 15-minute window. The refresh cookie keeps the security of HttpOnly for the long-lived part.

### Q: How do you handle card data? What's PCI?
**Say:**
- Card numbers never touch our server. Stripe's Payment Element is an iframe from Stripe that turns the card into a token (`pm_…`) in the browser.
- Our API only sees tokens and Stripe ids, which keeps us out of the heaviest PCI questionnaire.
- The order request even **rejects unknown fields**, so a card number sent by mistake is a 400, not something we log.

**Show:**
- `Orders/OrderDtos.cs:27`, `[JsonUnmappedMemberHandling(Disallow)]`;
- lesson 09, section 1.

### Q: How do you verify a webhook really came from Stripe?
**Say:**
- An HMAC-SHA256 signature of the timestamp plus the **raw body**, keyed with a secret only Stripe and we know.
- Read the body as raw text, because re-serializing changes the bytes.
- Compare in constant time, so the response time leaks nothing.
- Refuse timestamps older than 5 minutes, so a captured request can't be replayed.
- The endpoint is `[AllowAnonymous]`; the signature is its authentication.

**Show:**
- `Controllers/StripeWebhookController.cs:32-44`;
- the test helper that signs like Stripe: `StripeWebhookTests.cs:406`.

### Q: Where are your secrets?
**Say:**
- **Locally:** `dotnet user-secrets`, outside the repo.
- **On Azure:** Key Vault, read by the app's **managed identity**, so there's no password to the vault in the app's settings at all. The database login is also the managed identity (Entra-only, no SQL passwords).
- **CI** signs in to Azure with **GitHub OIDC**: a short-lived token, not a stored secret.

**Show:**
- `Program.cs:27`, `AddAzureKeyVault(..., new DefaultAzureCredential())`;
- `deploy/azure/main.bicep`;
- `.github/workflows/deploy.yml:11`, `id-token: write`.

### Q: Rate limiting: where, and why there?
**Say:**
- Sign-in and sign-up allow 10 a minute **per IP**. Identity's lockout already protects one account; this stops one machine trying one common password on thousands of accounts.
- Placing orders allows 5 a minute **per customer**. That stops card testing, where bots check stolen cards by placing small orders; they rotate IPs but need an account. Declines count too.
- The 429 carries `Retry-After`.
- **Not** on refresh: every page load calls it, and the browser check caught that a limit there signed people out.

**Show:**
- `Common/RateLimits.cs:39-49`;
- `Controllers/AuthController.cs:36`, the comment on refresh;
- `Program.cs:170`, `UseRateLimiter` after authentication.

**Follow-up:** *"Fixed window vs token bucket?"* A fixed window allows up to 2× the limit across a boundary, which is fine for rare actions. A token bucket gives a steady average with short bursts, which suits search or APIs. Lesson 14, section 8 has the table.

---

## 5. Performance and caching

### Q: What do you cache, and how do you keep it fresh?
**Say:**
- **Output caching** on the public catalog for 60 seconds, with every query string a separate entry.
- I wrote a custom policy, because the default skips any request with an `Authorization` header, which would mean signed-in shoppers never get the cache. The catalog is identical for everyone, so it's safe here and nowhere else.
- **Admin edits evict** the `catalog` tag at once.
- **Stock changes don't evict**, so "in stock" can be up to a minute old. That's acceptable because checkout never trusts the cache: it reserves against the real table. The rule: cache what's shown, never what's decided.
- Request locking prevents a cache stampede.

**Show:**
- `Common/Caching.cs:24-58`, the policy;
- `Caching.cs:66-74`, the eviction filter;
- `Controllers/CatalogController.cs:14`.

**Follow-up:** *"Two servers?"* The in-memory cache would differ per server, and eviction would hit only one. You'd move to Redis (`AddStackExchangeRedisOutputCache`); the policy code stays the same.

---

## 6. Architecture and .NET

### Q: Explain DI lifetimes with an example from your code.
**Say:**
- **Scoped**, one per request: `DbContext` and every service that uses it (`OrderService`, `CatalogService`).
- **Singleton**, one for the app: `FakePaymentGateway`, because it remembers charges in memory, and `TimeProvider`.
- **Transient**, new each time: `IPaymentGateway`, chosen from configuration by a factory.
- The trap: a singleton can't take a scoped service. The background job is a singleton, so it creates a scope per run, like ASP.NET Core does per request.

**Show:**
- `Program.cs:37-63`;
- `Jobs/MaintenanceJob.cs:47`, `CreateAsyncScope()`.

### Q: How do you run scheduled work in ASP.NET Core?
**Say:**
- A `BackgroundService` with a `PeriodicTimer`, which never overlaps runs.
- Each run gets a fresh DI scope.
- Exceptions are caught, because since .NET 6 an unhandled exception in a background service stops the whole app.
- An SQL Server application lock (`sp_getapplock`) means two copies of the API (a deploy overlap, a scale-out) never run it together.
- Every step is idempotent, so a crash mid-run is harmless.

**Show:**
- `Jobs/MaintenanceJob.cs`;
- `Jobs/MaintenanceService.cs`: `RunOnceAsync` and the lock.

**Follow-up:** *"Why not Hangfire or Azure Functions?"* For two small jobs, the built-in hosted service avoids a dependency. On the free App Service tier the app sleeps, and the job with it, so a production store would use a timer-triggered Function or a paid plan with Always On.

### Q: How do you validate configuration?
**Say:**
- The options pattern with `ValidateOnStart`, so a missing or wrong setting stops the app at boot with a clear message, not at the first customer's checkout.
- Data annotations (`[Range]`) for simple values; a hand-written `IValidateOptions` when rules involve several values, such as Stripe keys that must both be test or both be live.

**Show:**
- `Program.cs:58-59`;
- `Payments/PaymentsOptions.cs`, `PaymentsOptionsValidator`.

### Q: How do you model "approved, declined or needs 3-D Secure"?
**Say:**
- A closed record hierarchy, `ChargeResult.Approved | Declined | NeedsAction`, matched with a `switch`.
- It's C#'s version of a TypeScript discriminated union. The compiler and the pattern match make you handle each case, instead of a bag of nullable fields.

**Show:** `Payments/PaymentGateway.cs`; how `OrderService.PlaceAsync` matches it.

### Q: Money: decimal, double, cents?
**Say:**
- `decimal(10,2)` in the database and C#, never `double`, which can't represent 0.10 exactly.
- At Stripe's boundary we convert to integer cents.
- A fraction of a cent throws rather than rounds, because it would mean a bug upstream.

**Show:** `StripePaymentGateway.cs:121`, `ToMinorUnits`.

---

## 7. Testing

### Q: How do you test this?
**Say:**
- Mostly **integration tests through HTTP** with `WebApplicationFactory`, against a **real SQL Server in Docker** (Testcontainers), never an in-memory fake. In-memory providers don't enforce constraints, transactions or locking, which is exactly what I need to test.
- **Stripe:** the real SDK against **stripe-mock** (Stripe's official mock server, also in Docker) to prove our requests are valid, plus canned Stripe JSON for declines and 3-D Secure.
- **Webhooks:** tests sign payloads exactly like Stripe does.
- **Concurrency:** tests fire parallel requests and check the stock afterwards.
- **Front end:** Vitest and Testing Library, with the API mocked at `fetch`.

**Show:**
- `tests/Storefront.Api.Tests/ApiFactory.cs:23`, the SQL Server container;
- `StripeGatewayTests.cs:18`, stripe-mock;
- `StripeWebhookTests.cs:104`, four copies at once.

**Follow-up:** *"Isn't that slow?"* About 40 seconds for 269 tests: one shared container per run, with tests isolated by creating their own data.

---

## 8. DevOps

### Q: Walk me through your deployment.
**Say:**
- GitHub Actions: CI builds with warnings as errors, runs all tests, checks there are no pending EF model changes, and builds the Bicep.
- After CI passes on `main`, the deploy workflow:
  1. signs in to Azure with OIDC;
  2. builds an **EF migration bundle** and runs it behind a temporary firewall rule;
  3. grants the app's managed identity least-privilege database rights;
  4. deploys to App Service;
  5. smoke-tests `/api/health/ready`.
- Infrastructure is **Bicep**.
- Migrations run from CI, never at app startup, so two instances can't race to migrate.

**Show:** `.github/workflows/deploy.yml:50-64`; `deploy/azure/main.bicep`; lesson 10.

**Follow-up:** *"Liveness vs readiness?"* `/api/health` never touches the database: something pinging it every minute would keep the free database awake and burn its allowance. `/api/health/ready` checks the database, for the deploy's smoke test.

Be honest: the Azure pipeline is built and tested locally, and goes live in January.

---

## 9. Stories: things that went wrong
Interviewers love "tell me about a bug". Use the shape *situation → what I found → fix → what I learned*.

1. **The mock passed, the real API didn't.**
   - Stripe payments passed every test against stripe-mock. The first manual check against real Stripe test mode failed twice: Stripe.js had renamed an option (the card form silently never loaded), and the real API refuses two settings together that the mock accepted.
   - Fixed both, and added a test asserting we never send the rejected combination.
   - Lesson: a mock proves your requests are well-formed, not that they're accepted. Keep one real end-to-end check. (Lesson 09, section 10.)
2. **A security feature that only hurt real users.**
   - I rate-limited the token refresh along with sign-in. During a manual check at phone width, I kept getting signed out: every page load calls refresh, so ten page loads a minute hit the limit. An office sharing one IP would have shared those ten.
   - Removed the limit and added a test that refresh is never limited.
   - Lesson: limit what an attacker can guess; the refresh token is random and HttpOnly. (Lesson 14, section 7.)
3. **New advisories turned every PR red overnight.**
   - CI builds with warnings as errors, so new NuGet security advisories made unrelated PRs fail.
   - Traced the high-severity one with `dotnet nuget why` to a transitive package that even the newest upstream version still pinned. Fixed it with a direct reference to the patched version.
   - Lesson: keep the framework family on one version, and know how to override a transitive dependency. (Lesson 11.)
4. **The query EF wouldn't run.**
   - Reading an `sp_getapplock` result with `SqlQuery(...).SingleAsync()` failed: `Single` makes EF wrap the SQL in a subquery, and a `DECLARE`/`EXEC` batch can't be wrapped. The tests caught it.
   - Lesson: raw SQL that isn't a plain SELECT, materialize first. (Lesson 13, section 7.)

---

## 10. Trade-offs to say out loud
Seniority shows in what you chose **not** to do, and why:
- **No microservices.** One API and one database keep transactions simple. The order, stock and payment steps need to be atomic together.
- **Server-side confirm for Stripe**, not Stripe Checkout's redirect. It keeps the order all-or-nothing in one transaction; the cost is handling 3-D Secure in our page.
- **In-memory cache and rate-limit counters.** Correct for one instance; Redis is the next step for several.
- **Free tier hosting.** App Service F1 sleeps, so the background job sleeps too. Fine for a demo; for real traffic, Always On or a timer-triggered Function.
- **What's missing, and you'd add next:**
  - email (order confirmation, password reset);
  - observability (Application Insights / OpenTelemetry traces);
  - Stripe Radar rules;
  - a load test of the checkout race at volume.

---

## Practice routine
- **Day 1:** sections 0–2, out loud.
- **Day 2:** 3–4.
- **Day 3:** 5–7.
- **Day 4:** 8–10.
- **Day 5:** a mock interview. Ask me (Claude) to interview you from this page: random questions and follow-ups, with feedback on each answer.
