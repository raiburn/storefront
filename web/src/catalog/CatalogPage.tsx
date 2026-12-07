import { useEffect, useState } from "react";
import { Alert, Badge, Card, Checkbox, EmptyState, Grid, Input, Link, Pagination, Select, Skeleton, Stack, Text } from "@stylhero/ui";
import { Search } from "lucide-react";
import { api, formatRange, type Category, type Paged, type ProductQuery, type ProductSort, type ProductSummary } from "./api";

const PAGE_SIZE = 12;

export function CatalogPage({ onOpen }: { onOpen: (slug: string) => void }) {
  const [query, setQuery] = useState<ProductQuery>({ sort: "newest", page: 1 });
  const [searchText, setSearchText] = useState("");
  const [categories, setCategories] = useState<Category[]>([]);
  const [result, setResult] = useState<Paged<ProductSummary> | null>(null);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const ctrl = new AbortController();
    api.categories(ctrl.signal).then(setCategories, () => {});
    return () => ctrl.abort();
  }, []);

  // search as you type, after a short pause
  useEffect(() => {
    const t = setTimeout(() => setQuery((q) => (q.search === searchText ? q : { ...q, search: searchText, page: 1 })), 300);
    return () => clearTimeout(t);
  }, [searchText]);

  useEffect(() => {
    const ctrl = new AbortController();
    api.products({ ...query, pageSize: PAGE_SIZE }, ctrl.signal).then((r) => {
      setResult(r);
      setError(null);
    }, (e: unknown) => {
      if (!ctrl.signal.aborted) setError(e instanceof Error ? e.message : "Something went wrong");
    });
    return () => ctrl.abort();
  }, [query]);

  const update = (patch: ProductQuery) => setQuery((q) => ({ ...q, ...patch, page: patch.page ?? 1 }));

  return (
    <Stack gap={6}>
      <Text variant="h1">Shop</Text>

      <Stack direction="row" gap={4} wrap align="end">
        <Input
          label="Search"
          type="search"
          value={searchText}
          onChange={(e) => setSearchText(e.target.value)}
          start={<Search size={16} aria-hidden />}
          placeholder="Jacket, canvas, flannel…"
        />
        <Select label="Category" value={query.category ?? ""} onChange={(e) => update({ category: e.target.value || undefined })}>
          <option value="">All</option>
          {categories.map((c) => (
            <option key={c.slug} value={c.slug}>
              {c.name} ({c.productCount})
            </option>
          ))}
        </Select>
        <Select label="Sort by" value={query.sort} onChange={(e) => update({ sort: e.target.value as ProductSort })}>
          <option value="newest">Newest</option>
          <option value="priceAsc">Price, low to high</option>
          <option value="priceDesc">Price, high to low</option>
          <option value="name">Name</option>
        </Select>
        <Checkbox label="In stock only" checked={!!query.inStockOnly} onChange={(e) => update({ inStockOnly: e.target.checked })} />
      </Stack>

      {error ? (
        <Alert tone="danger" title="Couldn't load products">
          {error}. Is the API running on port 5080?
        </Alert>
      ) : !result ? (
        <Grid minChildWidth={220} aria-busy="true">
          {Array.from({ length: 4 }, (_, i) => (
            <Skeleton key={i} variant="rect" height={140} />
          ))}
        </Grid>
      ) : result.items.length === 0 ? (
        <EmptyState title="No products match">Try another search or category.</EmptyState>
      ) : (
        <>
          <Text tone="muted" aria-live="polite">
            {result.totalCount} {result.totalCount === 1 ? "product" : "products"}
          </Text>
          <Grid minChildWidth={220} role="list">
            {result.items.map((p) => (
              <div key={p.id} role="listitem">
                <Card
                  title={
                    <Link
                      tone="ink"
                      stretched
                      href={`?product=${p.slug}`}
                      onClick={(e) => {
                        e.preventDefault();
                        onOpen(p.slug);
                      }}
                    >
                      {p.name}
                    </Link>
                  }
                  subtitle={formatRange(p.minPrice, p.maxPrice)}
                  action={p.inStock ? null : <Badge tone="warning">Out of stock</Badge>}
                />
              </div>
            ))}
          </Grid>
          {result.totalPages > 1 && <Pagination page={result.page} count={result.totalPages} onPageChange={(page) => update({ page })} />}
        </>
      )}
    </Stack>
  );
}
