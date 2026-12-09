import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Paged } from "../catalog/api";
import { admin, authFor, mockApi, renderApp, type Call } from "../test/render";
import { slugify, type AdminCategory, type AdminProduct, type AdminProductSummary, type AdminVariant } from "./catalogApi";

const paged = <T,>(items: T[]): Paged<T> => ({ items, page: 1, pageSize: 20, totalCount: items.length, totalPages: 1 });
const signedInAdmin = { "POST /api/auth/refresh": authFor(admin) };
const categories: AdminCategory[] = [
  { id: 1, name: "Bags", slug: "bags", productCount: 1 },
  { id: 2, name: "Hats", slug: "hats", productCount: 0 },
];
const last = (calls: Call[], method: string, url: string) => calls.filter((c) => c.method === method && c.url === url).at(-1);

const variant = (over: Partial<AdminVariant> = {}): AdminVariant => ({
  id: 10, sku: "BAG-TOTE-OLV", name: "Olive", price: 64, isActive: true, available: 8, skuLocked: true, version: "AAAAAAAAB9E=", ...over,
});
const product = (over: Partial<AdminProduct> = {}): AdminProduct => ({
  id: 5, name: "Waxed Canvas Tote", slug: "waxed-canvas-tote", description: "Sturdy.", categoryId: 1, imageUrl: null, isActive: true,
  createdAt: "2026-12-09T10:00:00Z", updatedAt: null, variants: [variant()], version: "AAAAAAAAB9A=", ...over,
});

afterEach(() => vi.unstubAllGlobals());

describe("slugify", () => {
  it("matches the API's rule", () => {
    expect(slugify("Camisa Añil  Ñandú!")).toBe("camisa-anil-nandu");
    expect(slugify("  --Canvas / Work Jacket--  ")).toBe("canvas-work-jacket");
    expect(slugify("!!!")).toBe("");
  });
});

describe("admin products list", () => {
  it("shows every product with status, price range and stock", async () => {
    const summaries: AdminProductSummary[] = [
      { id: 5, name: "Waxed Canvas Tote", slug: "waxed-canvas-tote", category: "Bags", isActive: true, variantCount: 2, minPrice: 49, maxPrice: 64, available: 8, createdAt: "2026-12-09T10:00:00Z" },
      { id: 6, name: "Draft hat", slug: "draft-hat", category: "Hats", isActive: false, variantCount: 0, minPrice: null, maxPrice: null, available: 0, createdAt: "2026-12-09T11:00:00Z" },
    ];
    mockApi({ ...signedInAdmin, "/api/admin/categories": categories, "/api/admin/products": paged(summaries) });
    renderApp("/admin/products");

    const rows = within(await screen.findByRole("table")).getAllByRole("row");
    expect(within(rows[1]).getByRole("link", { name: "Waxed Canvas Tote" })).toHaveAttribute("href", "/admin/products/5");
    expect(within(rows[1]).getByText("Active")).toBeInTheDocument();
    expect(within(rows[1]).getByText("$49.00 – $64.00")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Inactive")).toBeInTheDocument();
    expect(within(rows[2]).getByText("—")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /New product/ })).toHaveAttribute("href", "/admin/products/new");
  });

  it("filters by category and status through the URL", async () => {
    const user = userEvent.setup();
    const calls = mockApi({ ...signedInAdmin, "/api/admin/categories": categories, "/api/admin/products": paged([]) });
    renderApp("/admin/products?status=inactive");

    expect(await screen.findByText("No products match")).toBeInTheDocument();
    await waitFor(() => expect(screen.getByLabelText("Category")).toHaveTextContent("Hats"));
    await user.selectOptions(screen.getByLabelText("Category"), "2");
    await waitFor(() => {
      const url = calls.filter((c) => c.url.startsWith("/api/admin/products?")).at(-1)!.url;
      expect(url).toContain("categoryId=2");
      expect(url).toContain("status=inactive");
    });
  });
});

describe("product editor", () => {
  it("creates a product with a slug that follows the name until edited", async () => {
    const user = userEvent.setup();
    const created = product({ id: 7, name: "Field Hat", slug: "field-hat", categoryId: 2, isActive: false, variants: [] });
    const calls = mockApi({
      ...signedInAdmin,
      "/api/admin/categories": categories,
      "POST /api/admin/products": { status: 201, body: created },
      "/api/admin/products/7": created,
    });
    renderApp("/admin/products/new");

    await user.type(await screen.findByLabelText("Name"), "Field Hat");
    expect(screen.getByLabelText("Slug")).toHaveValue("field-hat");
    await user.selectOptions(screen.getByLabelText("Category"), "2");
    await user.click(screen.getByRole("button", { name: "Create product" }));

    expect(last(calls, "POST", "/api/admin/products")?.body).toEqual({ name: "Field Hat", slug: "field-hat", description: "", categoryId: 2, imageUrl: null });
    expect(await screen.findByRole("heading", { name: "Field Hat" })).toBeInTheDocument();
    expect(screen.getByText("No variants yet")).toBeInTheDocument();
    // no active variant: the Active switch can't be turned on
    expect(screen.getByRole("switch", { name: /Active/ })).toBeDisabled();
  });

  it("keeps a slug typed by hand when the name changes", async () => {
    const user = userEvent.setup();
    mockApi({ ...signedInAdmin, "/api/admin/categories": categories });
    renderApp("/admin/products/new");

    await user.type(await screen.findByLabelText("Slug"), "my-own");
    await user.type(screen.getByLabelText("Name"), "Something else");
    expect(screen.getByLabelText("Slug")).toHaveValue("my-own");
  });

  it("saves with the version it loaded and offers a reload when someone else saved first", async () => {
    const user = userEvent.setup();
    const calls = mockApi({
      ...signedInAdmin,
      "/api/admin/categories": categories,
      "/api/admin/products/5": product(),
      "PUT /api/admin/products/5": { status: 409, body: { title: "Someone changed this while you were editing. Reload to see their changes, then make yours again." } },
    });
    renderApp("/admin/products/5");

    const nameInput = await screen.findByLabelText("Name");
    expect(screen.getByRole("button", { name: "Save changes" })).toBeDisabled(); // nothing changed yet
    await user.clear(nameInput);
    await user.type(nameInput, "Waxed Tote");
    expect(screen.getByLabelText("Slug")).toHaveValue("waxed-canvas-tote"); // an existing product's slug doesn't follow the name
    await user.click(screen.getByRole("button", { name: "Save changes" }));

    expect(last(calls, "PUT", "/api/admin/products/5")?.body).toMatchObject({ name: "Waxed Tote", isActive: true, version: "AAAAAAAAB9A=" });
    expect(await screen.findByText(/Someone changed this/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Reload" })).toBeInTheDocument();
  });

  it("shows a field error from the API next to its field", async () => {
    const user = userEvent.setup();
    mockApi({
      ...signedInAdmin,
      "/api/admin/categories": categories,
      "/api/admin/products/5": product(),
      "PUT /api/admin/products/5": { status: 400, body: { title: "One or more validation errors occurred.", errors: { Slug: ["Use lowercase letters, digits and single dashes, e.g. canvas-work-jacket."] } } },
    });
    renderApp("/admin/products/5");

    const slug = await screen.findByLabelText("Slug");
    await user.clear(slug);
    await user.type(slug, "Bad Slug");
    await user.click(screen.getByRole("button", { name: "Save changes" }));
    expect(await screen.findAllByText(/Use lowercase letters/)).not.toHaveLength(0);
    expect(slug).toHaveAccessibleDescription(/Use lowercase letters/);
  });

  it("lists variants with stock linked to the inventory, and adds one", async () => {
    const user = userEvent.setup();
    const withTwo = product({ variants: [variant(), variant({ id: 11, sku: "BAG-TOTE-BLK", name: "Black", price: 49, available: 0, skuLocked: false })] });
    const calls = mockApi({
      ...signedInAdmin,
      "/api/admin/categories": categories,
      "/api/admin/products/5": product(),
      "POST /api/admin/products/5/variants": { status: 201, body: withTwo },
    });
    renderApp("/admin/products/5");

    expect(await screen.findByRole("link", { name: "8 available of BAG-TOTE-OLV: open in inventory" })).toHaveAttribute("href", "/admin/inventory?sku=BAG-TOTE-OLV");
    await user.click(screen.getByRole("button", { name: /Add variant/ }));
    const dialog = await screen.findByRole("dialog", { name: "Add a variant" });
    await user.type(within(dialog).getByLabelText(/SKU/), "bag-tote-blk");
    await user.type(within(dialog).getByLabelText(/Name/), "Black");
    await user.type(within(dialog).getByLabelText(/Price/), "49");
    await user.click(within(dialog).getByRole("button", { name: "Add variant" }));

    expect(last(calls, "POST", "/api/admin/products/5/variants")?.body).toEqual({ sku: "BAG-TOTE-BLK", name: "Black", price: 49 });
    expect(await screen.findByText("BAG-TOTE-BLK")).toBeInTheDocument();
  });

  it("locks a used SKU and retires a variant", async () => {
    const user = userEvent.setup();
    const calls = mockApi({
      ...signedInAdmin,
      "/api/admin/categories": categories,
      "/api/admin/products/5": product(),
      "PUT /api/admin/products/5/variants/10": product({ variants: [variant({ isActive: false, version: "AAAAAAAAB9I=" })] }),
    });
    renderApp("/admin/products/5");

    await user.click(await screen.findByRole("button", { name: "Edit BAG-TOTE-OLV" }));
    const dialog = await screen.findByRole("dialog", { name: "Edit BAG-TOTE-OLV" });
    expect(within(dialog).getByLabelText(/SKU/)).toBeDisabled();
    expect(within(dialog).getByText("Locked: it has stock movements or orders.")).toBeInTheDocument();
    await user.click(within(dialog).getByRole("switch", { name: /Active/ }));
    await user.click(within(dialog).getByRole("button", { name: "Save variant" }));

    expect(last(calls, "PUT", "/api/admin/products/5/variants/10")?.body).toEqual({ sku: "BAG-TOTE-OLV", name: "Olive", price: 64, isActive: false, version: "AAAAAAAAB9E=" });
    expect(await screen.findByText("Retired")).toBeInTheDocument();
  });
});

describe("categories", () => {
  it("adds a category and only lets an empty one be deleted", async () => {
    const user = userEvent.setup();
    const calls = mockApi({
      ...signedInAdmin,
      "/api/admin/categories": categories,
      "POST /api/admin/categories": { status: 201, body: { id: 3, name: "Belts", slug: "belts", productCount: 0 } },
    });
    renderApp("/admin/categories");

    expect(await screen.findByRole("button", { name: "Delete Bags" })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Delete Hats" })).toBeEnabled();

    await user.type(screen.getByLabelText("Name"), "Belts");
    expect(screen.getByText("Slug: belts")).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: /Add/ }));
    expect(last(calls, "POST", "/api/admin/categories")?.body).toEqual({ name: "Belts", slug: null });
    expect(await screen.findByText("Belts is added.")).toBeInTheDocument();
  });
});

describe("inventory link", () => {
  it("starts the inventory search from ?sku=", async () => {
    const calls = mockApi({ ...signedInAdmin, "/api/warehouses": [], "/api/inventory": paged([]), "/api/inventory/movements": paged([]) });
    renderApp("/admin/inventory?sku=BAG-TOTE-OLV");

    expect(await screen.findByLabelText("Search")).toHaveValue("BAG-TOTE-OLV");
    await waitFor(() => expect(calls.some((c) => c.url.startsWith("/api/inventory?") && c.url.includes("search=BAG-TOTE-OLV"))).toBe(true));
  });
});
