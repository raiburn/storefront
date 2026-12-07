import { useEffect, useState } from "react";
import { useParams } from "react-router";
import { Alert, Badge, Button, RadioGroup, Spinner, Stack, Text } from "@stylhero/ui";
import { ArrowLeft } from "lucide-react";
import { api, ApiError, formatPrice, type ProductDetail } from "./api";

export function ProductPage() {
  const slug = useParams().slug!;
  const [product, setProduct] = useState<ProductDetail | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [variantId, setVariantId] = useState<string>("");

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
      <Button disabled title="Cart is the next feature">
        Add to cart
      </Button>
    </Stack>
  );
}
