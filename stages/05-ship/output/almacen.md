# Ship: almacén

PR: https://github.com/raiburn/storefront/pull/3

## Lambda check
- Nothing new uses local disk, background work or in-memory state between requests. Every stock change is one request and one SQL transaction.
- No new settings or secrets: `references/aws.md` is unchanged.
- Concurrency is handled in SQL Server (`rowversion`), not in process memory, so it holds with many Lambda instances at once.

## CI
Both jobs pass on the PR:
- **api**: restore, build with `-warnaserror`, 76 tests on SQL Server, no pending model changes.
- **web**: `npm ci`, typecheck, lint, 29 tests, build.

## CV
The Storefront data-model bullet lists products, variants, **inventory**, customers, orders and payments. Products, variants and customers were already true; inventory is true now; orders and payments are not yet (checkout feature). The "admin panel for products and orders" bullet is still ahead.

## What's left
- Phone-width check of `/admin/inventory` in a real browser (Chrome wouldn't resize).
- Stylhero candidates listed in `../04-web/output/almacen.md`.
- Reservations (`Reserved`) get filled by checkout.
- No deploy pipeline yet (CD): CI runs on every PR, but deploying to AWS is the last roadmap item.
