# Ship: cart

PR: https://github.com/raiburn/storefront/pull/4

## Lambda check
- The cart lives in SQL Server, keyed by the cookie or the user id. Nothing is kept in memory between requests, so any Lambda instance can serve any shopper.
- No new settings or secrets.
- Old guest carts pile up until a cleanup job exists. `Carts.UpdatedAt` is indexed for it. Noted in "What's left".

## CI
Both jobs must pass on the PR: **api** (build `-warnaserror`, 106 tests, no pending model changes) and **web** (typecheck, lint, 37 tests, build).

## CV
The Storefront bullet says "cart, checkout and order history". **Cart is now true**; checkout and order history are next.

## What's left
- Checkout and orders: reserve stock in the fulfillment almacén (`Reserved`), turn the cart into an order, lock prices on the order.
- Guest-cart cleanup job (EventBridge schedule on Lambda, with the deploy feature).
- Phone-width browser check of the cart and the inventory screens.
