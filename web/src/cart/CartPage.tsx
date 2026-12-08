import { useState } from "react";
import { Alert, Badge, Button, Card, EmptyState, IconButton, Link, NumberInput, Skeleton, Stack, Text } from "@stylhero/ui";
import { ShoppingBag, Trash2 } from "lucide-react";
import { HttpError } from "../auth/session";
import { formatPrice } from "../catalog/api";
import { cartApi, MAX_PER_LINE, problemText, type CartLine } from "./api";
import { useCart } from "./CartProvider";
import { useAuth } from "../auth/AuthProvider";

export function CartPage() {
  const { cart, update } = useCart();
  const { user } = useAuth();
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null); // the SKU being changed

  const run = async (sku: string, call: () => Promise<unknown>) => {
    setError(null);
    setBusy(sku);
    try {
      await call();
    } catch (e) {
      setError(e instanceof HttpError ? e.message : "Couldn't update your cart. Try again.");
    } finally {
      setBusy(null);
    }
  };

  if (!cart) return <Skeleton variant="rect" height={200} />;

  if (cart.items.length === 0)
    return (
      <Stack gap={6}>
        <Text variant="h1">Your cart</Text>
        <EmptyState
          icon={<ShoppingBag size={32} aria-hidden />}
          title="Your cart is empty"
          action={<Button href="/">Continue shopping</Button>}
        />
      </Stack>
    );

  return (
    <Stack gap={6}>
      <Text variant="h1">Your cart</Text>
      {error && <Alert tone="danger">{error}</Alert>}
      {cart.hasProblems && <Alert tone="warning">Some items need your attention before checkout.</Alert>}

      <Stack gap={3} role="list" aria-label="Items in your cart">
        {cart.items.map((line) => (
          <Line
            key={line.sku}
            line={line}
            busy={busy === line.sku}
            onQuantity={(q) => run(line.sku, () => update(() => cartApi.setQuantity(line.sku, q)))}
            onRemove={() => run(line.sku, () => update(() => cartApi.remove(line.sku)))}
          />
        ))}
      </Stack>

      <Card>
        <Stack gap={3}>
          <Stack direction="row" justify="space-between" align="center">
            <Text variant="h3" as="h2">Subtotal</Text>
            <Text variant="h3" as="p" aria-label={`Subtotal ${formatPrice(cart.subtotal)}`}>{formatPrice(cart.subtotal)}</Text>
          </Stack>
          <Text tone="muted" variant="small">
            {cart.itemCount} {cart.itemCount === 1 ? "item" : "items"}. Shipping is added at checkout. Prices include tax.
          </Text>
          {cart.hasProblems ? (
            <>
              <Button disabled aria-describedby="checkout-blocked">Checkout</Button>
              <Text tone="muted" variant="small" id="checkout-blocked">Fix the items above to check out.</Text>
            </>
          ) : (
            <>
              <Button href="/checkout">Checkout</Button>
              {!user && <Text tone="muted" variant="small">You'll sign in or create an account before paying. Your cart comes with you.</Text>}
            </>
          )}
        </Stack>
      </Card>
    </Stack>
  );
}

function Line({ line, busy, onQuantity, onRemove }: { line: CartLine; busy: boolean; onQuantity: (q: number) => void; onRemove: () => void }) {
  const problem = problemText(line);
  const unavailable = line.problem === "unavailable";
  return (
    <Card role="listitem" aria-label={`${line.productName}, ${line.variantName}`}>
      <Stack direction="row" gap={4} wrap align="center" justify="space-between">
        <Stack gap={1} style={{ minWidth: 200, flex: 1 }}>
          <Link href={`/products/${line.productSlug}`} tone="ink">
            {line.productName}
          </Link>
          <Text tone="muted" variant="small">
            {line.variantName} · {formatPrice(line.unitPrice)} each
            {line.previousPrice !== null && ` (was ${formatPrice(line.previousPrice)})`}
          </Text>
          {problem && (
            <Badge tone={unavailable || line.problem === "outOfStock" ? "danger" : "warning"} style={{ alignSelf: "start" }}>
              {problem}
            </Badge>
          )}
        </Stack>
        <Stack direction="row" gap={3} align="center">
          <NumberInput
            label={
              <>
                Quantity<span className="sh-visually-hidden">, {line.productName} {line.variantName}</span>
              </>
            }
            value={line.quantity}
            min={1}
            max={MAX_PER_LINE}
            disabled={busy || unavailable}
            onValueChange={(q) => q !== line.quantity && onQuantity(q)}
          />
          <Text as="p" style={{ minWidth: 80, textAlign: "end" }}>
            {line.problem ? "—" : formatPrice(line.lineTotal)}
          </Text>
          <IconButton label={`Remove ${line.productName} ${line.variantName}`} variant="ghost" onClick={onRemove} disabled={busy}>
            <Trash2 size={16} aria-hidden />
          </IconButton>
        </Stack>
      </Stack>
    </Card>
  );
}
