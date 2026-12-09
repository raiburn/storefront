// Types mirror src/Storefront.Api/Catalog/AdminCatalogDtos.cs.
import { apiFetch, HttpError } from "../auth/session";

export type AdminProductSummary = {
  id: number;
  name: string;
  slug: string;
  category: string;
  isActive: boolean;
  variantCount: number;
  minPrice: number | null;
  maxPrice: number | null;
  available: number;
  createdAt: string;
};

export type AdminVariant = { id: number; sku: string; name: string; price: number; isActive: boolean; available: number; skuLocked: boolean; version: string };

export type AdminProduct = {
  id: number;
  name: string;
  slug: string;
  description: string;
  categoryId: number;
  imageUrl: string | null;
  isActive: boolean;
  createdAt: string;
  updatedAt: string | null;
  variants: AdminVariant[];
  version: string;
};

export type AdminCategory = { id: number; name: string; slug: string; productCount: number };

export type ProductFields = { name: string; slug: string; description: string; categoryId: number; imageUrl: string };
export type VariantFields = { sku: string; name: string; price: number };

const json = (method: string, body: unknown) => ({ method, body: JSON.stringify(body) });
const blankToNull = (s: string) => (s.trim() === "" ? null : s.trim());

export const adminCatalogApi = {
  /** Only the create fields: a new product always starts inactive. */
  createProduct: ({ name, slug, description, categoryId, imageUrl }: ProductFields) =>
    apiFetch<AdminProduct>("/api/admin/products", json("POST", { name, slug: blankToNull(slug), description, categoryId, imageUrl: blankToNull(imageUrl) })),
  updateProduct: (id: number, f: ProductFields & { isActive: boolean; version: string }) =>
    apiFetch<AdminProduct>(`/api/admin/products/${id}`, json("PUT", { ...f, slug: blankToNull(f.slug), imageUrl: blankToNull(f.imageUrl) })),
  addVariant: (productId: number, f: VariantFields) => apiFetch<AdminProduct>(`/api/admin/products/${productId}/variants`, json("POST", f)),
  updateVariant: (productId: number, variantId: number, f: VariantFields & { isActive: boolean; version: string }) =>
    apiFetch<AdminProduct>(`/api/admin/products/${productId}/variants/${variantId}`, json("PUT", f)),
  createCategory: (name: string, slug: string) => apiFetch<AdminCategory>("/api/admin/categories", json("POST", { name, slug: blankToNull(slug) })),
  updateCategory: (id: number, name: string, slug: string) => apiFetch<AdminCategory>(`/api/admin/categories/${id}`, json("PUT", { name, slug: blankToNull(slug) })),
  deleteCategory: (id: number) => apiFetch<void>(`/api/admin/categories/${id}`, { method: "DELETE" }),
};

/** The same rule as AdminCatalogService.Slugify: "Camisa Añil!" → "camisa-anil". */
export function slugify(text: string) {
  return text
    .normalize("NFD") // "ñ" → "n" + a combining tilde…
    .replace(/\p{M}/gu, "") // …and the marks go
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, "-")
    .replace(/^-+|-+$/g, "")
    .slice(0, 200)
    .replace(/-+$/, "");
}

/**
 * A 400's field errors keyed by field name in camelCase. The API names a field "Slug" (from a [RegularExpression]
 * on the record) or "slug" (from the service); both end up as "slug".
 */
export function fieldErrors(e: unknown): Record<string, string> {
  if (!(e instanceof HttpError) || e.status !== 400) return {};
  const errors = (e.body as { errors?: Record<string, string[]> } | undefined)?.errors ?? {};
  return Object.fromEntries(Object.entries(errors).map(([k, v]) => [k.charAt(0).toLowerCase() + k.slice(1), v[0]]));
}

/** A 409 from a stale version: the page should offer to reload. */
export const isStale = (e: unknown) => e instanceof HttpError && e.status === 409 && /changed this while you were editing/.test(e.message);

export const priceRange = (min: number | null, max: number | null, format: (n: number) => string) =>
  min === null || max === null ? "—" : min === max ? format(min) : `${format(min)} – ${format(max)}`;
