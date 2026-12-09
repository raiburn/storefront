import { useEffect, useState } from "react";
import { useSearchParams } from "react-router";
import { Alert, Badge, Button, EmptyState, Input, Link, Pagination, Select, Skeleton, Stack, Table, Text } from "@stylhero/ui";
import { Package, Plus, Search } from "lucide-react";
import type { Paged } from "../catalog/api";
import { formatPrice } from "../catalog/api";
import { useApi } from "../inventory/api";
import { priceRange, type AdminCategory, type AdminProductSummary } from "./catalogApi";

const PAGE_SIZE = 20;

/** Every product, active or not. Filters live in the URL, like the admin orders list. */
export function AdminProductsPage() {
  const [params, setParams] = useSearchParams();
  const categoryId = params.get("categoryId") ?? "";
  const status = params.get("status") === "active" || params.get("status") === "inactive" ? params.get("status")! : "";
  const q = params.get("q") ?? "";
  const page = Math.max(1, Number(params.get("page")) || 1);
  const [search, setSearch] = useState(q);
  const { data: categories } = useApi<AdminCategory[]>("/api/admin/categories");

  /** Sets filters; any change but the page goes back to page 1. Empty values leave the URL. */
  const update = (next: Record<string, string | number>) =>
    setParams((p) => {
      const out = new URLSearchParams(p);
      for (const [k, v] of Object.entries(next)) {
        if (v === "" || v === 1) out.delete(k);
        else out.set(k, String(v));
      }
      if (!("page" in next)) out.delete("page");
      return out;
    });

  useEffect(() => {
    if (search.trim() === q) return;
    const t = setTimeout(() => update({ q: search.trim() }), 300);
    return () => clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `update` is recreated every render; `search` and `q` are what matter
  }, [search, q]);

  const api = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE) });
  if (categoryId) api.set("categoryId", categoryId);
  if (status) api.set("status", status);
  if (q) api.set("q", q);
  const { data, error } = useApi<Paged<AdminProductSummary>>(`/api/admin/products?${api}`);
  const filtered = Boolean(categoryId || status || q);

  return (
    <Stack gap={6}>
      <Stack direction="row" justify="space-between" align="center" wrap gap={3}>
        <Text variant="h1">Products</Text>
        <Button href="/admin/products/new">
          <Plus size={16} aria-hidden /> New product
        </Button>
      </Stack>
      <Stack direction="row" gap={3} wrap align="end">
        <Select label="Category" value={categoryId} onChange={(e) => update({ categoryId: e.target.value })}>
          <option value="">All</option>
          {categories?.map((c) => (
            <option key={c.id} value={c.id}>
              {c.name}
            </option>
          ))}
        </Select>
        <Select label="Status" value={status} onChange={(e) => update({ status: e.target.value })}>
          <option value="">All</option>
          <option value="active">Active</option>
          <option value="inactive">Inactive</option>
        </Select>
        <div style={{ flex: "1 1 260px" }}>
          <Input label="Search" type="search" value={search} onChange={(e) => setSearch(e.target.value)} start={<Search size={16} aria-hidden />} placeholder="Name, slug or SKU" />
        </div>
      </Stack>
      {error && <Alert tone="danger">{error}</Alert>}
      {!data && !error && <Skeleton variant="rect" height={200} />}
      {data && data.totalCount === 0 && (
        <EmptyState icon={<Package size={32} aria-hidden />} title={filtered ? "No products match" : "No products yet"} action={!filtered && <Button href="/admin/products/new">New product</Button>}>
          {filtered ? "Try another category, status or search." : "Products you create show up here."}
        </EmptyState>
      )}
      {data && data.totalCount > 0 && (
        <>
          <div style={{ overflowX: "auto" }}>
            <Table>
              <thead>
                <tr>
                  <th scope="col">Product</th>
                  <th scope="col">Category</th>
                  <th scope="col">Status</th>
                  <th scope="col" style={{ textAlign: "end" }}>Variants</th>
                  <th scope="col" style={{ textAlign: "end" }}>Price</th>
                  <th scope="col" style={{ textAlign: "end" }}>Available</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((p) => (
                  <tr key={p.id}>
                    <td>
                      <Stack gap={1}>
                        <Link href={`/admin/products/${p.id}`}>{p.name}</Link>
                        <Text variant="small" tone="muted">{p.slug}</Text>
                      </Stack>
                    </td>
                    <td>{p.category}</td>
                    <td>
                      <Badge tone={p.isActive ? "success" : "neutral"}>{p.isActive ? "Active" : "Inactive"}</Badge>
                    </td>
                    <td style={{ textAlign: "end" }}>{p.variantCount}</td>
                    <td style={{ textAlign: "end", whiteSpace: "nowrap" }}>{priceRange(p.minPrice, p.maxPrice, formatPrice)}</td>
                    <td style={{ textAlign: "end" }}>{p.available}</td>
                  </tr>
                ))}
              </tbody>
            </Table>
          </div>
          {data.totalPages > 1 && <Pagination page={data.page} count={data.totalPages} onPageChange={(p) => update({ page: p })} />}
        </>
      )}
    </Stack>
  );
}
