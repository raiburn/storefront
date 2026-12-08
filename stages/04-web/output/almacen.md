# Web: almacén

Inputs: `../01-spec/output/almacen.md`, `../03-api/output/almacen.md`. Next stage: `05-ship`.

## Screens built
One admin page, **`/admin/inventory`** ("Admin: inventory" in the account menu, behind `RequireAdmin`), with three tabs:
- **Stock** (existencias): filters for almacén, search (SKU or product, debounced) and "Low stock only". The table shows almacén, SKU, product · variant, on hand, reserved, available (with a *Low* badge) and reorder point, with pagination. Toolbar buttons:
  - **Transfer** opens the traspaso dialog: from/to selects (active almacenes only), SKU, quantity, reason.
  - **Record movement** opens the movement drawer blank, with almacén and SKU fields.
  - **Move** on a row opens the drawer for that existencia: type (receipt / issue / adjustment, with a hint for each), quantity or counted quantity, reason, reference; a reorder point with its own Save; and a **Timeline** of the last 5 movements.
- **Almacenes**: a table with code, name, SKUs in stock, units on hand, and the shipping almacén's badge ("Ship from here" on the others). An **Active** switch is disabled for the shipping almacén, with the reason in its title. "New almacén" opens a dialog (code is uppercased as you type).
- **Movements**: the ledger, filtered by almacén and exact SKU, newest first. It shows a signed change, on hand after, type badges (green in, red out), reason · reference, and who did it ("System" for opening balances).

Success shows a toast. API refusals show the API's own message in the form ("Only 3 of JKT-CNV-M-BRN available in HMO-01."). For a 400, the first field error is shown instead of the generic title.

Every tab has loading (Skeleton), empty (EmptyState) and error (Alert) states.

## Code
- `web/src/inventory/api.ts`: types mirroring `InventoryDtos.cs`, `inventoryApi` calls, `problemMessage()`, and a small `useApi(path)` hook (GET, aborts on change, keeps the last data while reloading).
- `web/src/inventory/InventoryPage.tsx`: the page, the panels, the drawer and the dialogs. Forms mount only while open, so each one starts fresh.
- `App.tsx`: route, menu item, `ToastProvider`.
- `src/test/setup.ts`: jsdom has no `HTMLDialogElement.showModal()`, so the test setup polyfills it by toggling `open`.

## Stylhero components used
Tabs, Table, Select, Input, Checkbox, Button, Badge, Pagination, Skeleton, EmptyState, Alert, Drawer, Dialog, NumberInput, Timeline, Switch, Text, Stack, useToast/ToastProvider. Nothing hand-rolled except a `<div style="overflow-x:auto">` around wide tables (as in UsersPage).

## Stylhero gaps found (candidates, not patched here)
1. **Tabs show a vertical scrollbar** on the tab list in Chrome when nothing overflows sideways: a little ⇕ at the right end. The underline probably overflows the list by a pixel while `overflow: auto` is on both axes; `overflow-y: hidden` would fix it.
2. **A field's hint shifts row alignment.** In a `Stack direction="row" align="end"`, a field with a hint sits higher than one without, so its input no longer lines up with a button or a sibling field. I worked around it with placeholders and a hint below the row. A Field option to reserve the hint space, or a `FieldRow` pattern, would fix it at the source.
3. Still open from accounts: `Card` can't take an `h1` title, `Grid` has no `as`, there's no exported `VisuallyHidden` (the page uses the `sh-visually-hidden` class).
4. A `Table` with built-in horizontal scroll on small screens would replace the wrapper div.

## Checks
- `npm run typecheck`, `npm run lint`, `npm test` (29 pass, 8 new in `inventory.test.tsx`), `npm run build`: all pass.
- **Browser, against the real API and the local database** (signed in as a local test admin; the real admin's password wasn't touched):
  - stock list with the migrated MAIN numbers;
  - created almacén `HMO-01` (toast);
  - transferred 3 jackets MAIN → HMO-01 (MAIN 12 → 9, HMO-01 3);
  - an issue of 5 from HMO-01 was refused with the API's message;
  - set a reorder point of 4, and the row showed *Low*;
  - the Movements tab showed both sides of the transfer by "Inventory Check" and the opening balances by "System".
- Two layout fixes came out of the browser check: the reorder point's Save button was aligned to the hint, and the SKU filter sat above the almacén select.
- **Not checked at phone width in the browser**: Chrome ignored the window resize twice (the window seems to be maximized). The tables scroll sideways inside their wrapper and the filter rows wrap, by construction, but I didn't see it at 390 px.
