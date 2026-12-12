# Data: Stripe payments

Spec: `../01-spec/output/stripe.md`. Next stage: `03-api`.

**No schema change, no migration.**
- `Orders.PaymentId` (nvarchar) already holds a provider's id: Stripe's `pi_…` fits as well as the fake's `fake_ch_…`.
- `Orders.RefundId` holds `re_…`.

Stripe's own records are the source of truth for money. The order keeps only the ids that point to them.

Old local orders paid with the fake gateway keep their `fake_ch_` ids. With `Payments:Provider=Stripe`, cancelling one fails, because Stripe never saw that payment. That only affects development databases, and switching the provider back to Fake fixes it.
