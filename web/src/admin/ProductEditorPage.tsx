import { useEffect, useState } from "react";
import { useNavigate, useParams } from "react-router";
import { Alert, Badge, Button, Card, Dialog, EmptyState, Input, Link, Select, Skeleton, Stack, Switch, Table, Text, Textarea, useToast } from "@stylhero/ui";
import { Pencil, Plus } from "lucide-react";
import { formatPrice } from "../catalog/api";
import { problemMessage, useApi } from "../inventory/api";
import {
  adminCatalogApi,
  fieldErrors,
  isStale,
  slugify,
  type AdminCategory,
  type AdminProduct,
  type AdminVariant,
  type ProductFields,
} from "./catalogApi";

/** /admin/products/new and /admin/products/:id. A new product is saved first; variants are added once it exists. */
export function ProductEditorPage() {
  const { id } = useParams();
  const isNew = id === undefined;
  const { data: product, error, reload } = useApi<AdminProduct>(isNew ? null : `/api/admin/products/${id}`);
  const { data: categories } = useApi<AdminCategory[]>("/api/admin/categories");

  if (error) return <Alert tone="danger">{error}</Alert>;
  if (!categories || (!isNew && !product)) return <Skeleton variant="rect" height={320} />;
  // key: a new version from the server (after a reload) starts the form over from it
  return <Editor key={product ? `${product.id}:${product.version}` : "new"} product={product ?? null} categories={categories} onReload={reload} />;
}

type Form = ProductFields & { isActive: boolean };

const formFrom = (p: AdminProduct | null, categories: AdminCategory[]): Form => ({
  name: p?.name ?? "",
  slug: p?.slug ?? "",
  description: p?.description ?? "",
  categoryId: p?.categoryId ?? categories[0]?.id ?? 0,
  imageUrl: p?.imageUrl ?? "",
  isActive: p?.isActive ?? false,
});

function Editor({ product, categories, onReload }: { product: AdminProduct | null; categories: AdminCategory[]; onReload: () => void }) {
  const navigate = useNavigate();
  const toast = useToast();
  const [saved, setSaved] = useState(product);
  const [form, setForm] = useState<Form>(() => formFrom(product, categories));
  // the slug follows the name until someone edits the slug itself (or the product already has one)
  const [slugEdited, setSlugEdited] = useState(product !== null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<{ message: string; stale: boolean } | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});
  const [variantDialog, setVariantDialog] = useState<AdminVariant | "new" | null>(null);

  const dirty = JSON.stringify(form) !== JSON.stringify(formFrom(saved, categories));
  // leaving the page (reload, close tab) with unsaved changes asks first
  useEffect(() => {
    if (!dirty) return;
    const warn = (e: BeforeUnloadEvent) => e.preventDefault();
    window.addEventListener("beforeunload", warn);
    return () => window.removeEventListener("beforeunload", warn);
  }, [dirty]);

  const set = <K extends keyof Form>(key: K, value: Form[K]) => setForm((f) => ({ ...f, [key]: value }));
  const setName = (name: string) => setForm((f) => ({ ...f, name, slug: slugEdited ? f.slug : slugify(name) }));

  const save = async () => {
    setBusy(true);
    setError(null);
    setErrors({});
    try {
      if (saved === null) {
        const created = await adminCatalogApi.createProduct(form);
        toast({ message: `${created.name} is created. Add a variant, then activate it.`, tone: "success" });
        navigate(`/admin/products/${created.id}`, { replace: true });
      } else {
        const updated = await adminCatalogApi.updateProduct(saved.id, { ...form, version: saved.version });
        setSaved(updated);
        setForm(formFrom(updated, categories));
        toast({ message: `${updated.name} is saved.`, tone: "success" });
      }
    } catch (e) {
      setErrors(fieldErrors(e));
      setError({ message: problemMessage(e, "Couldn't save the product. Try again."), stale: isStale(e) });
    } finally {
      setBusy(false);
    }
  };

  const activeVariants = saved?.variants.filter((v) => v.isActive).length ?? 0;

  return (
    <Stack gap={6}>
      <Stack direction="row" gap={3} align="center" wrap>
        <Text variant="h1">{saved ? saved.name : "New product"}</Text>
        {saved && <Badge tone={saved.isActive ? "success" : "neutral"}>{saved.isActive ? "Active" : "Inactive"}</Badge>}
      </Stack>

      {/* one column: the variants table needs the full width for SKU, name, price and stock */}
      <Stack gap={6}>
        <Card title="Details" titleAs="h2">
          <Stack gap={4}>
            <Input label="Name" value={form.name} onChange={(e) => setName(e.target.value)} maxLength={200} error={errors.name} required />
            <Input
              label="Slug"
              value={form.slug}
              onChange={(e) => (setSlugEdited(true), set("slug", e.target.value))}
              maxLength={200}
              error={errors.slug}
              hint={`The product's address: /products/${form.slug || "…"}`}
            />
            <Textarea label="Description" value={form.description} onChange={(e) => set("description", e.target.value)} maxLength={4000} rows={4} error={errors.description} />
            <Select label="Category" value={String(form.categoryId)} onChange={(e) => set("categoryId", Number(e.target.value))} error={errors.categoryId}>
              {categories.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </Select>
            <Stack direction="row" gap={4} align="end" wrap>
              <div style={{ flex: "1 1 260px" }}>
                <Input label="Image URL" type="url" value={form.imageUrl} onChange={(e) => set("imageUrl", e.target.value)} maxLength={500} error={errors.imageUrl} placeholder="https://…" />
              </div>
              {/^https?:\/\/\S+$/.test(form.imageUrl) && (
                <img src={form.imageUrl} alt="Image preview" width={72} height={72} style={{ objectFit: "cover", borderRadius: 8, border: "1px solid var(--sh-color-border, #ddd)" }} />
              )}
            </Stack>
            {saved && (
              <Switch
                label="Active: shown and sold in the shop"
                checked={form.isActive}
                onChange={(e) => set("isActive", e.target.checked)}
                disabled={!form.isActive && activeVariants === 0}
                title={!form.isActive && activeVariants === 0 ? "Add an active variant first" : undefined}
              />
            )}
            {error && (
              <Alert tone="danger">
                <Stack gap={2}>
                  <span>{error.message}</span>
                  {error.stale && (
                    <span>
                      <Button size="sm" variant="secondary" onClick={onReload}>
                        Reload
                      </Button>
                    </span>
                  )}
                </Stack>
              </Alert>
            )}
            <Stack direction="row" gap={3}>
              <Button onClick={save} loading={busy} disabled={saved !== null && !dirty}>
                {saved ? "Save changes" : "Create product"}
              </Button>
              <Button variant="ghost" href="/admin/products">
                Back to products
              </Button>
            </Stack>
          </Stack>
        </Card>

        <Card title="Variants" titleAs="h2">
          {!saved ? (
            <Text tone="muted">Create the product first, then add its variants (sizes, colors).</Text>
          ) : (
            <Stack gap={3}>
              {saved.variants.length === 0 ? (
                <EmptyState title="No variants yet">A product needs at least one active variant to be sold.</EmptyState>
              ) : (
                <div style={{ overflowX: "auto" }}>
                  <Table>
                    <thead>
                      <tr>
                        <th scope="col">SKU</th>
                        <th scope="col">Name</th>
                        <th scope="col" style={{ textAlign: "end" }}>Price</th>
                        <th scope="col" style={{ textAlign: "end" }}>Available</th>
                        <th scope="col">
                          <span className="sh-visually-hidden">Actions</span>
                        </th>
                      </tr>
                    </thead>
                    <tbody>
                      {saved.variants.map((v) => (
                        <tr key={v.id}>
                          <td>
                            <Stack direction="row" gap={2} align="center" wrap>
                              <span style={{ whiteSpace: "nowrap" }}>{v.sku}</span>
                              {!v.isActive && <Badge tone="neutral">Retired</Badge>}
                            </Stack>
                          </td>
                          <td>{v.name}</td>
                          <td style={{ textAlign: "end" }}>{formatPrice(v.price)}</td>
                          <td style={{ textAlign: "end" }}>
                            <Link href={`/admin/inventory?sku=${encodeURIComponent(v.sku)}`} aria-label={`${v.available} available of ${v.sku}: open in inventory`}>
                              {v.available}
                            </Link>
                          </td>
                          <td style={{ textAlign: "end" }}>
                            <Button size="sm" variant="ghost" onClick={() => setVariantDialog(v)} aria-label={`Edit ${v.sku}`}>
                              <Pencil size={14} aria-hidden />
                            </Button>
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </Table>
                </div>
              )}
              <Stack direction="row">
                <Button variant="secondary" onClick={() => setVariantDialog("new")}>
                  <Plus size={16} aria-hidden /> Add variant
                </Button>
              </Stack>
              <Text variant="small" tone="muted">
                Stock comes in through receipts in the inventory screen.
              </Text>
            </Stack>
          )}
        </Card>
      </Stack>

      {saved && variantDialog && (
        <VariantDialog productId={saved.id} variant={variantDialog === "new" ? null : variantDialog} onClose={() => setVariantDialog(null)} onSaved={setSaved} />
      )}
    </Stack>
  );
}

function VariantDialog({
  productId,
  variant,
  onClose,
  onSaved,
}: {
  productId: number;
  variant: AdminVariant | null;
  onClose: () => void;
  onSaved: (p: AdminProduct) => void;
}) {
  const toast = useToast();
  const [sku, setSku] = useState(variant?.sku ?? "");
  const [name, setName] = useState(variant?.name ?? "");
  const [price, setPrice] = useState(variant ? String(variant.price) : "");
  const [isActive, setIsActive] = useState(variant?.isActive ?? true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});

  const save = async () => {
    const amount = Number(price);
    if (price.trim() === "" || Number.isNaN(amount)) {
      setErrors({ price: "Enter a price, e.g. 49.00." });
      return;
    }
    setBusy(true);
    setError(null);
    setErrors({});
    try {
      const fields = { sku, name, price: amount };
      const product = variant
        ? await adminCatalogApi.updateVariant(productId, variant.id, { ...fields, isActive, version: variant.version })
        : await adminCatalogApi.addVariant(productId, fields);
      toast({ message: variant ? `${sku.toUpperCase()} is saved.` : `${sku.toUpperCase()} is added.`, tone: "success" });
      onSaved(product);
      onClose();
    } catch (e) {
      setErrors(fieldErrors(e));
      setError(problemMessage(e, "Couldn't save the variant. Try again."));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={variant ? `Edit ${variant.sku}` : "Add a variant"}
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button onClick={save} loading={busy}>{variant ? "Save variant" : "Add variant"}</Button>
        </>
      }
    >
      <Stack gap={3}>
        {error && <Alert tone="danger">{error}</Alert>}
        <Input
          label="SKU"
          value={sku}
          onChange={(e) => setSku(e.target.value.toUpperCase())}
          maxLength={64}
          error={errors.sku}
          disabled={variant?.skuLocked}
          hint={variant?.skuLocked ? "Locked: it has stock movements or orders." : "Letters, digits and dashes, e.g. JKT-CNV-M-BRN."}
          required
        />
        <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} maxLength={100} error={errors.name} placeholder="e.g. M / Brown" required />
        <Input label="Price" type="number" inputMode="decimal" min={0} step="0.01" value={price} onChange={(e) => setPrice(e.target.value)} error={errors.price} required />
        {variant && <Switch label="Active: shown and sold" checked={isActive} onChange={(e) => setIsActive(e.target.checked)} />}
      </Stack>
    </Dialog>
  );
}
