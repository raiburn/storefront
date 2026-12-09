# Ship: admin orders

- PR: https://github.com/raiburn/storefront/pull/6 (branch `feature/admin-orders`).
- CI: **green** (`api` 1m34s, `web` 24s) on the first run.
- Lesson: `learn/07-admin-orders.md`, linked from `learn/README.md`.
- README: feature list, API table (4 admin endpoints and the ledger `reference` filter), roadmap ("Admin: orders" done, "products and variants" open).

## Lambda check
Nothing new reads local disk, runs in the background, or keeps state in memory between requests. No new settings or secrets. The fake payment gateway's in-memory charges were the one problem (a refund after a restart failed); it's fixed, and Stripe replaces the fake before real traffic anyway.

## CV
The Storefront bullets mention an admin panel. Orders now exist; products and variants (next PR) finish it.

## What's left
- Oscar reads the lesson; merge after that (CI is green).
- Phone-width check of the admin screens.
- Stylhero candidates: a `Button` icon slot, and a `DescriptionList` for key/value rows.
- Next feature: admin products and variants.
