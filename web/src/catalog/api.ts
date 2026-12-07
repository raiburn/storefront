// Types mirror the C# DTOs in src/Storefront.Api/Catalog/CatalogDtos.cs.
// C# records serialize to camelCase JSON (PascalCase → camelCase is ASP.NET Core's default).

export type Category = { id: number; name: string; slug: string; productCount: number };

export type ProductSummary = {
  id: number;
  name: string;
  slug: string;
  categorySlug: string;
  imageUrl: string | null;
  minPrice: number;
  maxPrice: number;
  inStock: boolean;
};

export type Variant = { id: number; sku: string; name: string; price: number; stock: number };

export type ProductDetail = {
  id: number;
  name: string;
  slug: string;
  description: string;
  category: Category;
  imageUrl: string | null;
  variants: Variant[];
};

export type Paged<T> = { items: T[]; page: number; pageSize: number; totalCount: number; totalPages: number };

export type ProductSort = "newest" | "priceAsc" | "priceDesc" | "name";

export type ProductQuery = {
  search?: string;
  category?: string;
  sort?: ProductSort;
  inStockOnly?: boolean;
  page?: number;
  pageSize?: number;
};

const base = import.meta.env.VITE_API_URL ?? "";

async function get<T>(path: string, signal?: AbortSignal): Promise<T> {
  const res = await fetch(`${base}${path}`, { signal });
  if (!res.ok) throw new ApiError(res.status, `${res.status} ${res.statusText}`);
  return res.json() as Promise<T>;
}

export class ApiError extends Error {
  readonly status: number;
  constructor(status: number, message: string) {
    super(message);
    this.status = status;
  }
}

export function toSearchParams(q: ProductQuery): string {
  const p = new URLSearchParams();
  if (q.search?.trim()) p.set("search", q.search.trim());
  if (q.category) p.set("category", q.category);
  if (q.sort && q.sort !== "newest") p.set("sort", q.sort);
  if (q.inStockOnly) p.set("inStockOnly", "true");
  if (q.page && q.page > 1) p.set("page", String(q.page));
  if (q.pageSize) p.set("pageSize", String(q.pageSize));
  const s = p.toString();
  return s ? `?${s}` : "";
}

export const api = {
  categories: (signal?: AbortSignal) => get<Category[]>("/api/categories", signal),
  products: (q: ProductQuery, signal?: AbortSignal) => get<Paged<ProductSummary>>(`/api/products${toSearchParams(q)}`, signal),
  product: (slug: string, signal?: AbortSignal) => get<ProductDetail>(`/api/products/${encodeURIComponent(slug)}`, signal),
};

const money = new Intl.NumberFormat("en-US", { style: "currency", currency: "USD" });
export const formatPrice = (n: number) => money.format(n);
export const formatRange = (min: number, max: number) => (min === max ? formatPrice(min) : `${formatPrice(min)} – ${formatPrice(max)}`);
