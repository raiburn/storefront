# Web: cart

Inputs: `../01-spec/output/cart.md`, `../03-api/output/cart.md`. Next stage: `05-ship`.

## Screens built
- **Product page**:
  - a quantity `NumberInput`, capped at 10 and at the stock shown;
  - **Add to cart** with a loading state;
  - on success, a toast with a "View cart" action;
  - on refusal, the API's own message ("A cart line holds at most 10…").
- **App bar**: a cart `IconButton` ("Cart") inside a `CountBadge` that announces "3 items in cart" (hidden at 0).
- **Cart page `/cart`**:
  - **Each line:** product link, variant, unit price, "(was $55.00)" when the price changed, a problem `Badge` (no longer sold / out of stock / only N left), quantity `NumberInput`, line total, and a remove `IconButton`.
  - **Summary card:** subtotal from the server, item count, and a disabled **Checkout** button described by "Checkout is coming next".
  - **States:** a warning `Alert` when any line has a problem, an empty state with "Continue shopping", and an error `Alert`.
- **Sign-in / sign-up**: each `cartNotes` entry from the merge shows as a toast that stays until dismissed.

## Code
- `web/src/cart/api.ts`: types mirroring `CartDtos.cs`, `cartApi`, `MAX_PER_LINE`, `problemText()`.
- `web/src/cart/CartProvider.tsx`: holds the cart. It loads it only once the session is known, and again when the user changes (sign in / out moves the cart to another owner). It also exposes `update(call)`, which keeps whatever cart the API returns.
- `web/src/cart/CartPage.tsx`, changes in `catalog/ProductPage.tsx`, `App.tsx` (route, cart button, provider), and `auth/AuthProvider.tsx` + `auth/session.ts` (`cartNotes`).

## Stylhero components used
NumberInput, Button, IconButton, CountBadge, Card, Badge, Alert, EmptyState, Link, Skeleton, Stack, Text, useToast.

## Stylhero gaps found
- `Stack`'s `justify` takes raw CSS (`"space-between"`), while it reads like a shorthand. I wrote `"between"` and TypeScript allowed it, because the type is any `justifyContent` string. A union of the valid values would have caught it.
- Earlier ones still open: the Tabs scrollbar, hint-shifted row alignment, `Card` without `h1`, `Grid` without `as`, no `VisuallyHidden` export.

## Checks
- `npm run typecheck`, `npm run lint`, `npm test` (37 pass, 8 new in `cart.test.tsx`), `npm run build`: all pass. API: 106 pass.
- **Browser, against the real API and local database:**
  - signed out;
  - as a guest, added 2 × Flannel Shirt M/Red: toast and badge "2";
  - the cart page after a full reload still had the line (the guest cookie works);
  - signed in as the local test account, then reloaded the cart: same 2 shirts;
  - in SQL Server, exactly one cart, owned by the account; the guest cart is gone.
- **Two fixes came out of the browser check:**
  - the subtotal wasn't right-aligned (`justify="between"`);
  - Chrome named the disabled Checkout button by its `title` ("Checkout is the next feature"). It's now named "Checkout" and described by the note below it.
- Not checked: phone width (same window limitation as before), and the merge-cap toast in the browser. The cap is covered by an API test and a web test.
