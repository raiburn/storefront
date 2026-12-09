# Ship: admin products and variants

- PR: https://github.com/raiburn/storefront/pull/7 (branch `feature/admin-catalog`).
- CI: **green** on the first run (`api` 1m16s, `web` 14s).
- Lesson: `learn/08-admin-catalog.md`, linked from `learn/README.md`.
- README: feature list, API table, roadmap ("Admin: products, variants and categories" done).

## Lambda check
Nothing new reads disk, runs in the background, or keeps state in memory between requests. No new settings or secrets.

## CV
The Storefront bullets' "admin panel" is now true: orders (#6) and catalog (#7).

## What's left
- Oscar reads the lesson; merge after that.
- Phone-width check of the admin screens.
- Follow-ups:
  - a "Nothing on sale" badge for active products whose variants are all retired;
  - an in-app unsaved-changes guard (needs a data router);
  - Stylhero `Button` icon slot and `DescriptionList`.
- Next on the roadmap: Stripe payment gateway, then deploy to AWS (CD).
