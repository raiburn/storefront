# Ship: checkout and orders

PR: https://github.com/raiburn/storefront/pull/5

## Lambda check
- Nothing is kept in memory between requests **except the fake payment gateway's charge list**. That only matters for refunds: a refund on a different Lambda instance from the charge would fail. On Lambda the fake should be replaced by a real provider (Stripe) before taking real orders. The interface makes that one class plus one line in `Program.cs`.
- Order numbers come from a SQL Server sequence, so every instance shares them.
- New optional settings: `Checkout:Currency`, `Checkout:FlatShipping`, `Checkout:FreeShippingFrom`. No secrets.

## CI
Both jobs must pass on the PR:
- **api**: build `-warnaserror`, 133 tests, no pending model changes.
- **web**: typecheck, lint, 48 tests, build.

## CV
"cart, checkout and order history" is now true.

## What's left
- Admin: orders list, **mark shipped** (turns the reservation into an `Issue` movement), products and variants.
- Stripe (test mode) as a second `IPaymentGateway`, before the deploy takes real traffic.
- Emails (order placed, cancelled).
- Guest-cart cleanup job; deploy (CD).
- Phone-width browser check of the cart, checkout, orders and inventory screens.
