import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { mockApi, renderApp } from "../test/render";
import { formatRange, toSearchParams, type Paged, type ProductDetail, type ProductSummary } from "./api";

const jacket: ProductSummary = { id: 1, name: "Canvas Work Jacket", slug: "canvas-work-jacket", categorySlug: "outerwear", imageUrl: null, minPrice: 129, maxPrice: 129, inStock: true };
const vest: ProductSummary = { id: 2, name: "Old Vest", slug: "old-vest", categorySlug: "outerwear", imageUrl: null, minPrice: 40, maxPrice: 55, inStock: false };
const page = (items: ProductSummary[]): Paged<ProductSummary> => ({ items, page: 1, pageSize: 12, totalCount: items.length, totalPages: 1 });
const outerwear = [{ id: 1, name: "Outerwear", slug: "outerwear", productCount: 2 }];
const signedOut = { "POST /api/auth/refresh": { status: 401 } };

const shirt: ProductDetail = {
  id: 3, name: "Flannel Shirt", slug: "flannel-shirt", description: "Brushed flannel.", imageUrl: null,
  category: { id: 2, name: "Shirts", slug: "shirts", productCount: 0 },
  variants: [
    { id: 10, sku: "A", name: "S / Red", price: 49, stock: 0 },
    { id: 11, sku: "B", name: "M / Red", price: 52, stock: 3 },
  ],
};

afterEach(() => vi.unstubAllGlobals());

describe("toSearchParams", () => {
  it("leaves out defaults and trims the search", () => {
    expect(toSearchParams({ sort: "newest", page: 1, search: "  " })).toBe("");
    expect(toSearchParams({ search: " jacket ", category: "outerwear", sort: "priceAsc", inStockOnly: true, page: 2 })).toBe(
      "?search=jacket&category=outerwear&sort=priceAsc&inStockOnly=true&page=2",
    );
  });
});

describe("formatRange", () => {
  it("shows one price or a range", () => {
    expect(formatRange(129, 129)).toBe("$129.00");
    expect(formatRange(40, 55)).toBe("$40.00 – $55.00");
  });
});

describe("catalog page", () => {
  it("lists products with prices and stock", async () => {
    mockApi({ ...signedOut, "/api/categories": outerwear, "/api/products": page([jacket, vest]) });
    renderApp("/");

    const list = await screen.findByRole("list");
    expect(within(list).getAllByRole("listitem")).toHaveLength(2);
    expect(screen.getByText("$129.00")).toBeInTheDocument();
    expect(screen.getByText("$40.00 – $55.00")).toBeInTheDocument();
    expect(screen.getByText("Out of stock")).toBeInTheDocument();
    expect(screen.getByText("2 products")).toBeInTheDocument();
    expect(await screen.findByRole("option", { name: "Outerwear (2)" })).toBeInTheDocument();
  });

  it("filters by category and opens a product page", async () => {
    const calls = mockApi({ ...signedOut, "/api/categories": outerwear, "/api/products": page([jacket]), "/api/products/canvas-work-jacket": { ...shirt, name: "Canvas Work Jacket" } });
    const user = userEvent.setup();
    renderApp("/");

    await user.selectOptions(screen.getByLabelText("Category"), await screen.findByRole("option", { name: "Outerwear (2)" }));
    expect(calls.filter((c) => c.url.startsWith("/api/products?")).at(-1)?.url).toBe("/api/products?category=outerwear&pageSize=12");

    await user.click(await screen.findByRole("link", { name: "Canvas Work Jacket" }));
    expect(await screen.findByRole("heading", { level: 1, name: "Canvas Work Jacket" })).toBeInTheDocument();
  });

  it("says when nothing matches", async () => {
    mockApi({ ...signedOut, "/api/categories": [], "/api/products": page([]) });
    renderApp("/");
    expect(await screen.findByText("No products match")).toBeInTheDocument();
  });

  it("shows an error when the API is down", async () => {
    mockApi({ ...signedOut, "/api/categories": [], "/api/products": { status: 500 } });
    renderApp("/");
    expect(await screen.findByText("Couldn't load products")).toBeInTheDocument();
  });
});

describe("product page", () => {
  it("preselects the first variant in stock and shows its price", async () => {
    mockApi({ ...signedOut, "/api/products/flannel-shirt": shirt });
    renderApp("/products/flannel-shirt");

    expect(await screen.findByRole("heading", { name: "Flannel Shirt" })).toBeInTheDocument();
    expect(screen.getByRole("radio", { name: /M \/ Red/ })).toBeChecked();
    expect(screen.getByRole("radio", { name: /S \/ Red/ })).toBeDisabled();
    expect(screen.getByText("$52.00")).toBeInTheDocument();
  });

  it("says when the product doesn't exist", async () => {
    mockApi(signedOut);
    renderApp("/products/nope");
    expect(await screen.findByText("This product isn't available.")).toBeInTheDocument();
  });
});
