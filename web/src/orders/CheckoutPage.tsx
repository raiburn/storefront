import { useCallback, useRef, useState, type FormEvent } from "react";
import { useNavigate } from "react-router";
import { Alert, Button, Card, Divider, EmptyState, Input, Skeleton, Stack, Text } from "@stylhero/ui";
import { ShoppingBag } from "lucide-react";
import { HttpError } from "../auth/session";
import { useCart } from "../cart/CartProvider";
import { formatPrice } from "../catalog/api";
import { problemMessage, useApi } from "../inventory/api";
import { SummaryRow } from "./SummaryRow";
import { actionNeeded, ordersApi, type Address, type CheckoutQuote, type Order, type PaymentConfig, type PaymentInput } from "./api";
import { PaymentFields, type PaymentDriver } from "./payment";

type AddressField = keyof Address;

const addressFields: { name: AddressField; label: string; autoComplete: string; optional?: boolean }[] = [
  { name: "fullName", label: "Full name", autoComplete: "name" },
  { name: "line1", label: "Address", autoComplete: "address-line1" },
  { name: "line2", label: "Apartment, suite (optional)", autoComplete: "address-line2", optional: true },
  { name: "city", label: "City", autoComplete: "address-level2" },
  { name: "state", label: "State", autoComplete: "address-level1" },
  { name: "postalCode", label: "Postal code", autoComplete: "postal-code" },
  { name: "country", label: "Country", autoComplete: "country-name" },
  { name: "phone", label: "Phone", autoComplete: "tel" },
];

const emptyAddress: Address = { fullName: "", line1: "", line2: "", city: "", state: "", postalCode: "", country: "Mexico", phone: "" };

/** Server field names ("Address.FullName") → this form's fields ("fullName"). */
function fieldErrors(e: unknown): Record<string, string> {
  const errors = e instanceof HttpError ? (e.body as { errors?: Record<string, string[]> } | undefined)?.errors : undefined;
  const out: Record<string, string> = {};
  for (const [key, messages] of Object.entries(errors ?? {})) {
    const field = key.split(".").at(-1)!;
    out[field.charAt(0).toLowerCase() + field.slice(1)] = messages[0];
  }
  return out;
}

export function CheckoutPage() {
  const { data: quote, error: loadError, reload } = useApi<CheckoutQuote>("/api/checkout/quote");
  const { data: paymentConfig, error: paymentConfigError } = useApi<PaymentConfig>("/api/checkout/payment-config");
  const { reload: reloadCart } = useCart();
  const navigate = useNavigate();

  const [address, setAddress] = useState<Address>(emptyAddress);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [error, setError] = useState<string | null>(null);
  const [placing, setPlacing] = useState(false);
  // one key per attempt: a retry of the same request (lost connection) must not make a second order
  const [key, setKey] = useState(() => crypto.randomUUID());
  // the payment form hands us its driver when it's ready; a ref, because changing it needn't re-render
  const payment = useRef<PaymentDriver | null>(null);
  const onPaymentReady = useCallback((driver: PaymentDriver | null) => {
    payment.current = driver;
  }, []);

  if (loadError) return <Alert tone="danger">{loadError}</Alert>;
  if (!quote) return <Skeleton variant="rect" height={320} />;

  if (quote.cart.items.length === 0)
    return (
      <Stack gap={6}>
        <Text variant="h1">Checkout</Text>
        <EmptyState icon={<ShoppingBag size={32} aria-hidden />} title="Your cart is empty" action={<Button href="/">Continue shopping</Button>} />
      </Stack>
    );

  const validate = () => {
    const found: Record<string, string> = {};
    for (const f of addressFields) if (!f.optional && !(address[f.name] ?? "").trim()) found[f.name] = `Enter your ${f.label.toLowerCase()}.`;
    return found;
  };

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    const found = validate();
    setErrors(found);
    if (Object.keys(found).length > 0) return;

    const driver = payment.current;
    if (!driver) {
      setError("The payment form is still loading. Try again in a moment.");
      return;
    }
    setPlacing(true);
    try {
      const collected = await driver.collect();
      if ("error" in collected) {
        setError(collected.error);
        return;
      }
      const place = (pay: PaymentInput) =>
        ordersApi.place(key, { address: { ...address, line2: address.line2?.trim() || null }, payment: pay, expectedTotal: quote.total });

      let order: Order;
      try {
        order = await place({ paymentMethodId: collected.paymentMethodId });
      } catch (err) {
        // 3-D Secure: nothing was kept yet. Show the bank's check, then place the same order again with that payment.
        const action = actionNeeded(err);
        if (!action) throw err;
        const confirmed = await driver.authenticate(action.clientSecret);
        if ("error" in confirmed) {
          setKey(crypto.randomUUID());
          setError(confirmed.error);
          return;
        }
        order = await place({ paymentIntentId: action.paymentIntentId }); // same key: the same attempt, finished
      }
      reloadCart(); // the order emptied it
      navigate(`/orders/${order.number}`, { replace: true, state: { placed: true } });
    } catch (err) {
      if (err instanceof HttpError) {
        setKey(crypto.randomUUID()); // the API answered, so the next attempt is a new request
        setErrors(fieldErrors(err));
        if (err.status === 409) reload(); // prices or stock changed: show the new numbers
      }
      setError(problemMessage(err, "Couldn't place your order. Check your connection and try again."));
    } finally {
      setPlacing(false);
    }
  };

  const setField = (name: AddressField, value: string) => setAddress((a) => ({ ...a, [name]: value }));

  return (
    <Stack gap={6}>
      <Text variant="h1">Checkout</Text>
      {!quote.canPlaceOrder && (
        <Alert tone="warning">
          Some items in your cart need attention. <Button variant="ghost" size="sm" href="/cart">Back to cart</Button>
        </Alert>
      )}
      <form onSubmit={submit} noValidate aria-label="Checkout">
        <Stack direction="row" gap={6} wrap align="start">
          <Stack gap={6} style={{ flex: "2 1 420px", minWidth: 0 }}>
            <Card title="Shipping address" titleAs="h2">
              <Stack gap={3}>
                {addressFields.map((f) => (
                  <Input
                    key={f.name}
                    label={f.label}
                    value={address[f.name] ?? ""}
                    onChange={(e) => setField(f.name, e.target.value)}
                    autoComplete={f.autoComplete}
                    error={errors[f.name]}
                    required={!f.optional}
                  />
                ))}
              </Stack>
            </Card>
            <Card title="Payment" titleAs="h2">
              {paymentConfigError ? (
                <Alert tone="danger">{paymentConfigError}</Alert>
              ) : !paymentConfig ? (
                <Skeleton variant="rect" height={120} />
              ) : (
                <PaymentFields config={paymentConfig} amount={quote.total} currency={quote.currency} onReady={onPaymentReady} />
              )}
            </Card>
          </Stack>

          <Card title="Order summary" titleAs="h2" style={{ flex: "1 1 280px" }}>
            <Stack gap={3}>
              <Stack gap={2} role="list" aria-label="Items">
                {quote.cart.items.map((l) => (
                  <Stack key={l.sku} direction="row" justify="space-between" gap={3} role="listitem">
                    <Text>
                      {l.productName} · {l.variantName} × {l.quantity}
                    </Text>
                    <Text>{formatPrice(l.lineTotal)}</Text>
                  </Stack>
                ))}
              </Stack>
              <Divider />
              <SummaryRow label="Subtotal" value={formatPrice(quote.subtotal)} />
              <SummaryRow label="Shipping" value={quote.shippingCost === 0 ? "Free" : formatPrice(quote.shippingCost)} />
              {quote.shippingCost > 0 && (
                <Text tone="muted" variant="small">
                  Free shipping from {formatPrice(quote.freeShippingFrom)}.
                </Text>
              )}
              <Divider />
              <SummaryRow label="Total" value={formatPrice(quote.total)} strong />
              <Text tone="muted" variant="small">Prices include tax.</Text>
              {error && <Alert tone="danger">{error}</Alert>}
              <Button type="submit" loading={placing} disabled={!quote.canPlaceOrder}>
                Place order · {formatPrice(quote.total)}
              </Button>
            </Stack>
          </Card>
        </Stack>
      </form>
    </Stack>
  );
}
