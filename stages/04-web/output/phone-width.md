# Web: phone-width check

A fix with no behaviour change, so it starts at 04-web (CLAUDE.md). Earlier features all said "not checked at phone width: Chrome won't resize the window".

## How it was checked
Chrome still ignores window resizes here, so each page was loaded into a **390 px wide iframe** (a common phone width) on the same origin. A script then compared the page's `scrollWidth` with its `clientWidth`, and listed any element sticking out past the right edge. Screenshots of checkout, the admin order page and inventory, side by side, confirmed the layouts stack sensibly.

Pages checked (14), signed in as the admin:
- `/`, `/products/:slug`, `/cart`, `/checkout`, `/orders`, `/orders/:number`;
- `/admin/orders`, `/admin/orders/:number`, `/admin/products`, `/admin/products/:id`, `/admin/products/new`, `/admin/categories`, `/admin/users`, `/admin/inventory`.

`/signin` and `/register` were checked while signed out.

## Found and fixed
**Three admin pages were wider than the phone:** the product editor (469 px), Users (618 px) and Inventory (731 px). The tables correctly scroll inside Stylhero's `.sh-table-wrap`, but that wrapper isn't a positioned element. So the `position: absolute` screen-reader labels (`.sh-visually-hidden`) inside table cells escaped its overflow clip and widened the page.

Fix in `web/src/index.css`: `.sh-table-wrap { position: relative; }`, with a comment. After it, all 14 pages are exactly the viewport's width.

## Stylhero gap
`.sh-table-wrap` should set `position: relative` itself. Until it does, the override stays.

## Also found, fixed elsewhere
`POST /api/auth/refresh` had a 10-per-minute rate limit in PR #13. Loading admin pages one after another signed the admin out after ten loads. It was fixed there: refresh isn't limited.

## Not covered by automated tests
jsdom has no layout, so Vitest can't measure widths. The check is manual; repeat it with the same iframe script when adding wide tables.
