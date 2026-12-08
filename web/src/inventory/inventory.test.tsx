import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { admin, authFor, customer, mockApi, renderApp } from "../test/render";
import type { Paged } from "../catalog/api";
import type { InventoryRow, Movement, Warehouse } from "./api";

/** The last call to a path with a method, ignoring the sign-in refresh. */
const sent = (calls: { method: string; url: string; body: unknown; auth: string | null }[], method: string, url: string) =>
  calls.filter((c) => c.method === method && c.url === url).at(-1);

const paged = <T,>(items: T[]): Paged<T> => ({ items, page: 1, pageSize: 25, totalCount: items.length, totalPages: 1 });

const warehouses: Warehouse[] = [
  { code: "MAIN", name: "Main warehouse", isActive: true, isFulfillment: true, skus: 6, onHand: 55 },
  { code: "HMO-01", name: "Hermosillo", isActive: true, isFulfillment: false, skus: 1, onHand: 3 },
];

const rows: InventoryRow[] = [
  { warehouse: "MAIN", sku: "JKT-CNV-M-BRN", product: "Canvas Work Jacket", variant: "M / Brown", onHand: 12, reserved: 2, available: 10, reorderPoint: 5, isLow: false },
  { warehouse: "MAIN", sku: "SHT-FLN-L-GRN", product: "Flannel Shirt", variant: "L / Green plaid", onHand: 4, reserved: 0, available: 4, reorderPoint: 5, isLow: true },
];

const movement = (over: Partial<Movement> = {}): Movement => ({
  id: 1, warehouse: "MAIN", sku: "JKT-CNV-M-BRN", product: "Canvas Work Jacket", variant: "M / Brown",
  type: "receipt", quantity: 5, onHandAfter: 17, reason: "Supplier delivery", reference: "PO-1",
  createdAt: "2026-12-08T10:00:00Z", createdBy: "Boss", transferId: null, ...over,
});

const signedInAdmin = { "POST /api/auth/refresh": authFor(admin), "/api/warehouses": warehouses };

afterEach(() => vi.unstubAllGlobals());

describe("inventory page", () => {
  it("keeps customers out", async () => {
    mockApi({ "POST /api/auth/refresh": authFor(customer), "/api/products": paged([]), "/api/categories": [] });
    renderApp("/admin/inventory");
    await waitFor(() => expect(screen.queryByRole("heading", { name: "Inventory" })).not.toBeInTheDocument());
    expect(await screen.findByText("No products match")).toBeInTheDocument();
  });

  it("lists stock, marks low rows and filters to low stock", async () => {
    const calls = mockApi({ ...signedInAdmin, "/api/inventory": paged(rows) });
    const user = userEvent.setup();
    renderApp("/admin/inventory");

    const table = await screen.findByRole("table");
    const low = within(table).getByRole("row", { name: /SHT-FLN-L-GRN/ });
    expect(within(low).getByText("Low")).toBeInTheDocument();
    expect(within(table).getByRole("row", { name: /JKT-CNV-M-BRN/ })).not.toHaveTextContent("Low");

    await user.click(screen.getByRole("checkbox", { name: "Low stock only" }));
    await waitFor(() => expect(calls.some((c) => c.url.startsWith("/api/inventory?") && c.url.includes("lowStock=true"))).toBe(true));
  });

  it("records a receipt from a row and shows its history", async () => {
    const calls = mockApi({
      ...signedInAdmin,
      "/api/inventory": paged(rows),
      "/api/inventory/movements": paged([movement({ type: "openingBalance", quantity: 12, onHandAfter: 12, reason: "Opening balance", reference: null, createdBy: null })]),
      "POST /api/inventory/movements": { status: 201, body: movement() },
    });
    const user = userEvent.setup();
    renderApp("/admin/inventory");

    await user.click(await screen.findByRole("button", { name: "Move stock: JKT-CNV-M-BRN in MAIN" }));
    const drawer = await screen.findByRole("dialog", { name: "JKT-CNV-M-BRN · MAIN" });
    expect(await within(drawer).findByText("Opening balance +12 → 12")).toBeInTheDocument();

    const qty = within(drawer).getByRole("spinbutton", { name: "Quantity" });
    await user.clear(qty);
    await user.type(qty, "5");
    await user.tab();
    await user.type(within(drawer).getByRole("textbox", { name: "Reason" }), "Supplier delivery");
    await user.type(within(drawer).getByRole("textbox", { name: /Reference/ }), "PO-1");
    await user.click(within(drawer).getByRole("button", { name: "Save movement" }));

    await waitFor(() => expect(sent(calls, "POST", "/api/inventory/movements")?.body).toEqual({
      warehouse: "MAIN", sku: "JKT-CNV-M-BRN", type: "receipt", quantity: 5, reason: "Supplier delivery", reference: "PO-1",
    }));
    expect(sent(calls, "POST", "/api/inventory/movements")?.auth).toBe("Bearer token-a1");
    expect(await screen.findByText("Receipt saved: JKT-CNV-M-BRN in MAIN now has 17.")).toBeInTheDocument();
  });

  it("sends an adjustment as the counted total", async () => {
    const calls = mockApi({
      ...signedInAdmin,
      "/api/inventory": paged(rows),
      "/api/inventory/movements": paged([]),
      "POST /api/inventory/movements": { status: 201, body: movement({ type: "adjustment", quantity: -2, onHandAfter: 10 }) },
    });
    const user = userEvent.setup();
    renderApp("/admin/inventory");

    await user.click(await screen.findByRole("button", { name: "Move stock: JKT-CNV-M-BRN in MAIN" }));
    const drawer = await screen.findByRole("dialog", { name: "JKT-CNV-M-BRN · MAIN" });
    await user.selectOptions(within(drawer).getByRole("combobox", { name: "Type" }), "adjustment");
    const counted = within(drawer).getByRole("spinbutton", { name: "Counted quantity" });
    await user.clear(counted);
    await user.type(counted, "10");
    await user.tab();
    await user.type(within(drawer).getByRole("textbox", { name: "Reason" }), "Monthly count");
    await user.click(within(drawer).getByRole("button", { name: "Save movement" }));

    await waitFor(() => expect(sent(calls, "POST", "/api/inventory/movements")?.body).toMatchObject({ type: "adjustment", countedQuantity: 10 }));
    expect(sent(calls, "POST", "/api/inventory/movements")?.body).not.toHaveProperty("quantity");
  });

  it("shows the API's reason when a movement is refused", async () => {
    mockApi({
      ...signedInAdmin,
      "/api/inventory": paged(rows),
      "/api/inventory/movements": paged([]),
      "POST /api/inventory/movements": { status: 409, body: { title: "Only 10 of JKT-CNV-M-BRN available in MAIN." } },
    });
    const user = userEvent.setup();
    renderApp("/admin/inventory");

    await user.click(await screen.findByRole("button", { name: "Move stock: JKT-CNV-M-BRN in MAIN" }));
    const drawer = await screen.findByRole("dialog", { name: "JKT-CNV-M-BRN · MAIN" });
    await user.selectOptions(within(drawer).getByRole("combobox", { name: "Type" }), "issue");
    await user.type(within(drawer).getByRole("textbox", { name: "Reason" }), "Sold");
    await user.click(within(drawer).getByRole("button", { name: "Save movement" }));

    expect(await within(drawer).findByText("Only 10 of JKT-CNV-M-BRN available in MAIN.")).toBeInTheDocument();
  });

  it("transfers between almacenes", async () => {
    const calls = mockApi({
      ...signedInAdmin,
      "/api/inventory": paged(rows),
      "POST /api/inventory/transfers": {
        status: 201,
        body: { transferId: "t1", out: movement({ type: "transferOut", quantity: -3 }), in: movement({ warehouse: "HMO-01", type: "transferIn", quantity: 3 }) },
      },
    });
    const user = userEvent.setup();
    renderApp("/admin/inventory");

    await user.click(await screen.findByRole("button", { name: "Transfer" }));
    const dialog = await screen.findByRole("dialog", { name: "Transfer stock" });
    expect(within(dialog).getByRole("combobox", { name: "From" })).toHaveValue("MAIN");
    expect(within(dialog).getByRole("combobox", { name: "To" })).toHaveValue("HMO-01");
    await user.type(within(dialog).getByRole("textbox", { name: "SKU" }), "JKT-CNV-M-BRN");
    const qty = within(dialog).getByRole("spinbutton", { name: "Quantity" });
    await user.clear(qty);
    await user.type(qty, "3");
    await user.tab();
    await user.type(within(dialog).getByRole("textbox", { name: "Reason" }), "Restock");
    await user.click(within(dialog).getByRole("button", { name: "Transfer" }));

    await waitFor(() => expect(sent(calls, "POST", "/api/inventory/transfers")?.body).toEqual({ from: "MAIN", to: "HMO-01", sku: "JKT-CNV-M-BRN", quantity: 3, reason: "Restock" }));
    expect(await screen.findByText("Moved 3 of JKT-CNV-M-BRN from MAIN to HMO-01.")).toBeInTheDocument();
  });

  it("creates an almacén and shows which one ships", async () => {
    const calls = mockApi({
      ...signedInAdmin,
      "/api/inventory": paged(rows),
      "POST /api/warehouses": { status: 201, body: { code: "CUU-01", name: "Chihuahua", isActive: true, isFulfillment: false, skus: 0, onHand: 0 } },
    });
    const user = userEvent.setup();
    renderApp("/admin/inventory");

    await user.click(await screen.findByRole("tab", { name: "Almacenes" }));
    expect(await screen.findByText("Ships online orders")).toBeInTheDocument();
    expect(screen.getByRole("switch", { name: "Active: MAIN" })).toBeDisabled();

    await user.click(screen.getByRole("button", { name: "New almacén" }));
    const dialog = await screen.findByRole("dialog", { name: "New almacén" });
    await user.type(within(dialog).getByRole("textbox", { name: "Code" }), "cuu-01");
    await user.type(within(dialog).getByRole("textbox", { name: "Name" }), "Chihuahua");
    await user.click(within(dialog).getByRole("button", { name: "Create" }));

    await waitFor(() => expect(sent(calls, "POST", "/api/warehouses")?.body).toEqual({ code: "CUU-01", name: "Chihuahua" }));
  });

  it("lists the ledger with signed changes and who did it", async () => {
    mockApi({
      ...signedInAdmin,
      "/api/inventory": paged(rows),
      "/api/inventory/movements": paged([movement({ id: 2, type: "issue", quantity: -1, onHandAfter: 16, reason: "Damaged", reference: null }), movement()]),
    });
    const user = userEvent.setup();
    renderApp("/admin/inventory");

    await user.click(await screen.findByRole("tab", { name: "Movements" }));
    const panel = await screen.findByRole("tabpanel");
    const issue = await within(panel).findByRole("row", { name: /Damaged/ });
    expect(issue).toHaveTextContent("Issue");
    expect(issue).toHaveTextContent("-1");
    expect(within(panel).getByRole("row", { name: /Supplier delivery/ })).toHaveTextContent("+5");
    expect(within(panel).getAllByRole("row", { name: /Boss/ })).toHaveLength(2);
  });
});
