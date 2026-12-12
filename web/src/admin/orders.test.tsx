import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Paged } from "../catalog/api";
import type { AdminOrder, AdminOrderSummary } from "../orders/api";
import { order } from "../test/orders";
import { admin, authFor, customer, mockApi, renderApp, type Call } from "../test/render";

const paged = <T,>(items: T[], over: Partial<Paged<T>> = {}): Paged<T> => ({ items, page: 1, pageSize: 20, totalCount: items.length, totalPages: 1, ...over });

const summary = (over: Partial<AdminOrderSummary> = {}): AdminOrderSummary => ({
  number: "SF-100001", status: "paid", placedAt: "2026-12-08T18:00:00Z", customerEmail: "ana@example.com", itemCount: 2, total: 45, currency: "USD", disputeStatus: null, disputeOpen: false, ...over,
});

const adminOrder = (over: Partial<AdminOrder> = {}): AdminOrder => ({
  order: order(), customerEmail: "ana@example.com", warehouse: "MAIN", paymentId: "fake_ch_1", paymentUrl: null, refundId: null, canShip: true,
  disputeId: null, disputeStatus: null, disputeOpen: false, disputeUrl: null, refundFailure: null, ...over,
});

const signedInAdmin = { "POST /api/auth/refresh": authFor(admin) };
const listCalls = (calls: Call[]) => calls.filter((c) => c.method === "GET" && c.url.startsWith("/api/admin/orders?")).map((c) => c.url);
const last = (calls: Call[], method: string, url: string) => calls.filter((c) => c.method === method && c.url === url).at(-1);

afterEach(() => vi.unstubAllGlobals());

describe("admin orders list", () => {
  it("keeps customers out", async () => {
    mockApi({ "POST /api/auth/refresh": authFor(customer), "/api/products": paged([]), "/api/categories": [] });
    renderApp("/admin/orders");
    expect(await screen.findByText("No products match")).toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Orders" })).not.toBeInTheDocument();
  });

  it("lists every customer's orders with a link to each", async () => {
    mockApi({
      ...signedInAdmin,
      "/api/admin/orders": paged([summary(), summary({ number: "SF-100002", status: "shipped", customerEmail: "luis@example.com", total: 80 })]),
    });
    renderApp("/admin/orders");

    const table = await screen.findByRole("table");
    const rows = within(table).getAllByRole("row");
    expect(within(rows[1]).getByRole("link", { name: "SF-100001" })).toHaveAttribute("href", "/admin/orders/SF-100001");
    expect(within(rows[1]).getByText("ana@example.com")).toBeInTheDocument();
    expect(within(rows[1]).getByText("Paid")).toBeInTheDocument();
    expect(within(rows[2]).getByText("luis@example.com")).toBeInTheDocument();
    expect(within(rows[2]).getByText("Shipped")).toBeInTheDocument();
    expect(within(rows[2]).getByText("$80.00")).toBeInTheDocument();
  });

  it("flags orders with an open dispute", async () => {
    mockApi({
      ...signedInAdmin,
      "/api/admin/orders": paged([summary({ disputeStatus: "needs_response", disputeOpen: true }), summary({ number: "SF-100002", disputeStatus: "won" })]),
    });
    renderApp("/admin/orders");

    const rows = within(await screen.findByRole("table")).getAllByRole("row");
    expect(within(rows[1]).getByText("Disputed")).toBeInTheDocument();
    expect(within(rows[2]).queryByText("Disputed")).not.toBeInTheDocument();
  });

  it("filters by status and search, through the URL", async () => {
    const user = userEvent.setup();
    const calls = mockApi({ ...signedInAdmin, "/api/admin/orders": paged([]) });
    renderApp("/admin/orders?status=shipped");

    // the status from the URL is already applied
    expect(await screen.findByText("No orders match")).toBeInTheDocument();
    expect(screen.getByLabelText("Status")).toHaveValue("shipped");
    expect(listCalls(calls)[0]).toContain("status=shipped");

    await user.selectOptions(screen.getByLabelText("Status"), "paid");
    await waitFor(() => expect(listCalls(calls).at(-1)).toContain("status=paid"));

    await user.type(screen.getByLabelText("Search"), "ana@");
    await waitFor(() => expect(listCalls(calls).at(-1)).toContain("q=ana%40"));
    expect(listCalls(calls).at(-1)).toContain("status=paid");
  });

  it("says when there are no orders at all", async () => {
    mockApi({ ...signedInAdmin, "/api/admin/orders": paged([]) });
    renderApp("/admin/orders");
    expect(await screen.findByText("No orders yet")).toBeInTheDocument();
  });
});

describe("admin order page", () => {
  it("shows the order with the customer, almacén and payment", async () => {
    mockApi({ ...signedInAdmin, "/api/admin/orders/SF-100001": adminOrder() });
    renderApp("/admin/orders/SF-100001");

    expect(await screen.findByRole("heading", { name: "Order SF-100001" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Store" })).toBeInTheDocument();
    expect(screen.getByText("ana@example.com")).toBeInTheDocument();
    expect(screen.getByText("MAIN")).toBeInTheDocument();
    expect(screen.getByText("fake_ch_1")).toBeInTheDocument();
    expect(screen.getByRole("list", { name: "Items in this order" })).toBeInTheDocument();
  });

  it("links a Stripe payment to Stripe's dashboard", async () => {
    const url = "https://dashboard.stripe.com/test/payments/pi_123";
    mockApi({ ...signedInAdmin, "/api/admin/orders/SF-100001": adminOrder({ paymentId: "pi_123", paymentUrl: url }) });
    renderApp("/admin/orders/SF-100001");

    expect(await screen.findByRole("link", { name: /Open the payment in Stripe/ })).toHaveAttribute("href", url);
  });

  it("warns about an open dispute, links to it, and offers no ship or cancel", async () => {
    const url = "https://dashboard.stripe.com/test/disputes/du_1";
    mockApi({
      ...signedInAdmin,
      "/api/admin/orders/SF-100001": adminOrder({
        canShip: false, order: order({ canCancel: false }),
        disputeId: "du_1", disputeStatus: "needs_response", disputeOpen: true, disputeUrl: url,
      }),
    });
    renderApp("/admin/orders/SF-100001");

    expect(await screen.findByText("This payment is disputed (needs response)")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Open the dispute in Stripe/ })).toHaveAttribute("href", url);
    expect(screen.queryByRole("button", { name: /Mark shipped/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Cancel order/ })).not.toBeInTheDocument();
  });

  it("shows a closed dispute's result in the store card, without the warning", async () => {
    mockApi({ ...signedInAdmin, "/api/admin/orders/SF-100001": adminOrder({ disputeId: "du_1", disputeStatus: "won", disputeOpen: false }) });
    renderApp("/admin/orders/SF-100001");

    expect(await screen.findByText("won")).toBeInTheDocument();
    expect(screen.queryByText(/This payment is disputed/)).not.toBeInTheDocument();
  });

  it("warns when Stripe couldn't refund", async () => {
    mockApi({ ...signedInAdmin, "/api/admin/orders/SF-100001": adminOrder({ refundFailure: "expired_or_canceled_card" }) });
    renderApp("/admin/orders/SF-100001");

    expect(await screen.findByText("The refund failed")).toBeInTheDocument();
    expect(screen.getByText(/expired or canceled card/)).toBeInTheDocument();
  });

  it("marks the order shipped with tracking and shows the result", async () => {
    const user = userEvent.setup();
    let shipped = false;
    const shippedOrder = adminOrder({
      canShip: false,
      order: order({
        status: "shipped", canCancel: false, shippedAt: "2026-12-09T10:00:00Z", carrier: "DHL", trackingNumber: "JD0146",
        events: [...order().events, { status: "shipped", at: "2026-12-09T10:00:00Z", note: "Shipped." }],
      }),
    });
    const calls = mockApi({
      ...signedInAdmin,
      "/api/admin/orders/SF-100001": () => (shipped ? shippedOrder : adminOrder()),
      "POST /api/admin/orders/SF-100001/ship": () => ((shipped = true), shippedOrder),
    });
    renderApp("/admin/orders/SF-100001");

    await user.click(await screen.findByRole("button", { name: "Mark shipped" }));
    const dialog = await screen.findByRole("dialog", { name: "Ship order SF-100001?" });
    await user.type(within(dialog).getByLabelText("Carrier (optional)"), "DHL");
    await user.type(within(dialog).getByLabelText("Tracking number (optional)"), "JD0146");
    await user.click(within(dialog).getByRole("button", { name: "Mark shipped" }));

    expect(last(calls, "POST", "/api/admin/orders/SF-100001/ship")?.body).toEqual({ carrier: "DHL", trackingNumber: "JD0146" });
    expect(await screen.findByText("Order SF-100001 is shipped. 2 items left MAIN.")).toBeInTheDocument();
    expect(await screen.findByRole("heading", { name: "Shipment" })).toBeInTheDocument();
    expect(screen.getByText("JD0146")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Mark shipped" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel order" })).not.toBeInTheDocument();
  });

  it("shows why shipping failed", async () => {
    const user = userEvent.setup();
    mockApi({
      ...signedInAdmin,
      "/api/admin/orders/SF-100001": adminOrder(),
      "POST /api/admin/orders/SF-100001/ship": { status: 409, body: { title: "SHT-FLN-M-RED no longer has 2 reserved for this order. Check the inventory before shipping." } },
    });
    renderApp("/admin/orders/SF-100001");

    await user.click(await screen.findByRole("button", { name: "Mark shipped" }));
    const dialog = await screen.findByRole("dialog");
    await user.click(within(dialog).getByRole("button", { name: "Mark shipped" }));
    expect(await within(dialog).findByText(/SHT-FLN-M-RED no longer has 2 reserved/)).toBeInTheDocument();
  });

  it("cancels for the store only with a reason", async () => {
    const user = userEvent.setup();
    const calls = mockApi({
      ...signedInAdmin,
      "/api/admin/orders/SF-100001": adminOrder(),
      "POST /api/admin/orders/SF-100001/cancel": adminOrder({ canShip: false, refundId: "fake_re_1", order: order({ status: "cancelled", canCancel: false }) }),
    });
    renderApp("/admin/orders/SF-100001");

    await user.click(await screen.findByRole("button", { name: "Cancel order" }));
    const dialog = await screen.findByRole("dialog", { name: "Cancel order SF-100001?" });
    await user.click(within(dialog).getByRole("button", { name: "Cancel order" }));
    expect(await within(dialog).findByText("Say why the store is cancelling.")).toBeInTheDocument();
    expect(last(calls, "POST", "/api/admin/orders/SF-100001/cancel")).toBeUndefined();

    await user.type(within(dialog).getByLabelText(/Reason/), "Damaged at packing");
    await user.click(within(dialog).getByRole("button", { name: "Cancel order" }));
    expect(last(calls, "POST", "/api/admin/orders/SF-100001/cancel")?.body).toEqual({ reason: "Damaged at packing" });
    expect(await screen.findByText("Order SF-100001 is cancelled and $45.00 was refunded.")).toBeInTheDocument();
  });
});

describe("customer order page", () => {
  it("shows the carrier and tracking number once shipped", async () => {
    mockApi({
      "POST /api/auth/refresh": authFor(customer),
      "/api/orders/SF-100001": { status: 200, body: order({ status: "shipped", canCancel: false, shippedAt: "2026-12-09T10:00:00Z", carrier: "DHL", trackingNumber: "JD0146" }) },
    });
    renderApp("/orders/SF-100001");

    expect(await screen.findByRole("heading", { name: "Shipment" })).toBeInTheDocument();
    expect(screen.getByText("DHL")).toBeInTheDocument();
    expect(screen.getByText("JD0146")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel order" })).not.toBeInTheDocument();
  });
});
