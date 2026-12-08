import { useEffect, useState } from "react";
import { useNavigate, useParams } from "react-router";
import { Alert, Badge, Button, NumberInput, RadioGroup, Spinner, Stack, Text, useToast } from "@stylhero/ui";
import { ArrowLeft, ShoppingCart } from "lucide-react";
import { HttpError } from "../auth/session";
import { cartApi, MAX_PER_LINE } from "../cart/api";
import { useCart } from "../cart/CartProvider";
import { api, ApiError, formatPrice, type ProductDetail } from "./api";

export function ProductPage() {
  const slug = useParams().slug!;
  const [product, setProduct] = useState<ProductDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [variantId, setVariantId] = useState<string>("");
  const [quantity, setQuantity] = useState(1);
  const [adding, setAdding] = useState(false);
  const [addError, setAddError] = useState<string | null>(null);
  const { update } = useCart();
  const toast = useToast();
  const navigate = useNavigate();

  useEffect(() => {
    const ctrl = new AbortController();
    api.product(slug, ctrl.signal).then(
      (p) => {
        setProduct(p);
        // preselect the first variant that can be bought
        setVariantId(String((p.variants.find((v) => v.stock > 0) ?? p.variants[0])?.id ?? ""));
      },
      (e: unknown) => {
        if (ctrl.signal.aborted) return;
        setError(e instanceof ApiError && e.status === 404 ? "This product isn't available." : "Couldn't load this product.");
      },
    );
    return () => ctrl.abort();
  }, [slug]);

  const back = (
    <Button variant="ghost" href="/">
      <ArrowLeft size={16} aria-hidden /> All products
    </Button>
  );

  if (error)
    return (
      <Stack gap={4} align="start">
        {back}
        <Alert tone="danger">{error}</Alert>
      </Stack>
    );
  if (!product) return <Spinner label="Loading product" />;

  const selected = product.variants.find((v) => String(v.id) === variantId);
  const maxQuantity = Math.max(1, Math.min(MAX_PER_LINE, selected?.stock ?? 1));

  const addToCart = async () => {
    if (!selected) return;
    setAddError(null);
    setAdding(true);
    try {
      const qty = Math.min(quantity, maxQuantity);
      await update(() => cartApi.add(selected.sku, qty));
      toast({ message: `Added ${qty} × ${product.name} (${selected.name}) to your cart.`, tone: "success", action: { label: "View cart", onClick: () => navigate("/cart") } });
    } catch (e) {
      // the API explains why: "Only 3 of … available.", "A cart line holds at most 10…"
      setAddError(e instanceof HttpError ? e.message : "Couldn't add to your cart. Try again.");
    } finally {
      setAdding(false);
    }
  };

  return (
    <Stack gap={6} align="start">
      {back}
      <Stack gap={2}>
        <Text tone="muted">{product.category.name}</Text>
        <Text variant="h1">{product.name}</Text>
        {selected && <Text variant="lead">{formatPrice(selected.price)}</Text>}
      </Stack>
      <Text>{product.description}</Text>
      <RadioGroup
        legend="Option"
        value={variantId}
        onValueChange={setVariantId}
        options={product.variants.map((v) => ({
          value: String(v.id),
          label: v.name,
          hint: v.stock > 0 ? `${formatPrice(v.price)} · ${v.stock} left` : "Out of stock",
          disabled: v.stock === 0,
        }))}
      />
      {selected && selected.stock === 0 && <Badge tone="warning">Out of stock</Badge>}
      {selected && selected.stock > 0 && (
        <NumberInput label="Quantity" value={Math.min(quantity, maxQuantity)} onValueChange={setQuantity} min={1} max={maxQuantity} />
      )}
      {addError && <Alert tone="danger">{addError}</Alert>}
      <Button onClick={addToCart} loading={adding} disabled={!selected || selected.stock === 0}>
        <ShoppingCart size={16} aria-hidden /> Add to cart
      </Button>
    </Stack>
  );
}
