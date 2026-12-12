# Web: Stripe webhooks

API: `../../03-api/output/stripe-webhooks.md`. Next stage: `05-ship`.

## What changed
- **`orders/api.ts`:**
  - `AdminOrderSummary` gains `disputeStatus` and `disputeOpen`.
  - `AdminOrder` gains `disputeId`, `disputeStatus`, `disputeOpen`, `disputeUrl` and `refundFailure`.
  - `disputeLabel` turns `needs_response` into "needs response".
- **`admin/OrdersPage.tsx`:**
  - The list shows a danger `Badge` "Disputed" next to the status while a dispute is open.
  - The order page shows:
    - a danger `Alert` for an open dispute, with an external `Link` to it in Stripe;
    - a danger `Alert` "The refund failed" with Stripe's reason;
    - a "Dispute" row in the Store card once a dispute is closed (won or lost).
  - Ship and Cancel are hidden while a dispute is open, because the API sends `canShip` and `canCancel` as false.

## Changes from the spec
- The spec said the Ship button would be **disabled with the reason**. The page already hides actions that can't run, so it stays consistent: the buttons are hidden, and the red `Alert` above says why ("Don't ship or cancel until the dispute is resolved").

## Tests
`admin/orders.test.tsx`, 4 more tests:
- the list flags open disputes only;
- the dispute alert and its link appear, with no ship or cancel buttons;
- a closed dispute shows in the Store card without the alert;
- the refund-failed alert appears.

Total: **74 web tests pass**. `tsc -b`, `oxlint` and `vite build` are clean.

## Stylhero
No gaps: `Alert` with `title`, `Badge` and `Link external` covered it.

## Not checked in the browser
The admin pages need Oscar's admin sign-in, and a real dispute needs the Stripe CLI (`stripe login` is his). This is part of the manual check in the ship note.
