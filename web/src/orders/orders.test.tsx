import { screen, waitFor, within } from "@testing-library/react";
import userEvent, { type UserEvent } from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { authFor, customer, mockApi, renderApp, type Call } from "../test/render";
import type { Cart, CartLine } from "../cart/api";
import { parseExpiry, type CheckoutQuote, type Order } from "./api";

const signedIn = { "POST /api/auth/refresh": authFor(customer) };
const signedOut = { "POST /api/auth/refresh": { status: 401 } };

const line = (over: Partial<CartLine> = {}): CartLine => ({
  sku: "SHT-FLN-M-RED", productName: "Flannel Shirt", productSlug: "flannel-shirt", variantName: "M / Red", imageUrl: null,
  unitPrice: 20, quantity: 2, lineTotal: 40, available: 20, problem: null, previousPrice: null, ...over,
});
const cartOf = (...items: CartLine[]): Cart => ({
  items,
  itemCount: items.reduce((n, l) => n + l.quantity, 0),
  subtotal: items.filter((l) => !l.problem).reduce((n, l) => n + l.lineTotal, 0),
  hasProblems: items.some((l) => l.problem),
});
const quoteOf = (cart: Cart, shippingCost = 5): CheckoutQuote => ({
  cart, subtotal: cart.subtotal, shippingCost, total: cart.subtotal + shippingCost, currency: "USD", freeShippingFrom: 75,
  canPlaceOrder: cart.items.length > 0 && !cart.hasProblems,
});

const order = (over: Partial<Order> = {}): Order => ({
  number: "SF-100001", status: "paid", placedAt: "2026-12-08T18:00:00Z", currency: "USD",
  subtotal: 40, shippingCost: 5, total: 45, itemCount: 2,
  lines: [{ sku: "SHT-FLN-M-RED", productName: "Flannel Shirt", variantName: "M / Red", productSlug: "flannel-shirt", unitPrice: 20, quantity: 2, lineTotal: 40 }],
  address: { fullName: "Ana López", line1: "Calle Rosales 12", line2: null, city: "Hermosillo", state: "Sonora", postalCode: "83000", country: "Mexico", phone: "6620000000" },
  events: [{ status: "paid", at: "2026-12-08T18:00:00Z", note: "Order placed and paid." }],
  canCancel: true,
  ...over,
});

/** Orders have a `status` field, which mockApi would read as an HTTP status: wrap them. */
const ok = (body: Order) => ({ status: 200, body });

const sent = (calls: Call[], method: string, url: string) => calls.filter((c) => c.method === method && c.url === url);

async function fillCheckout(user: UserEvent, card = "4242 4242 4242 4242") {
  await user.type(await screen.findByLabelText("Full name"), "Ana López");
  await user.type(screen.getByLabelText("Address"), "Calle Rosales 12");
  await user.type(screen.getByLabelText("City"), "Hermosillo");
  await user.type(screen.getByLabelText("State"), "Sonora");
  await user.type(screen.getByLabelText("Postal code"), "83000");
  await user.type(screen.getByLabelText("Phone"), "6620000000");
  await user.type(screen.getByLabelText("Card number"), card);
  await user.type(screen.getByLabelText("Expiry (MM/YY)"), "12/30");
  await user.type(screen.getByLabelText("CVC"), "123");
}

afterEach(() => vi.unstubAllGlobals());

describe("parseExpiry", () => {
  it("reads MM/YY and MM/YYYY and rejects the rest", () => {
    expect(parseExpiry("12/28")).toEqual({ month: 12, year: 2028 });
    expect(parseExpiry(" 3 / 2031 ")).toEqual({ month: 3, year: 2031 });
    expect(parseExpiry("13/28")).toBeNull();
    expect(parseExpiry("1228")).toBeNull();
  });
});

describe("checkout", () => {
  it("sends a guest to sign in first", async () => {
    mockApi({ ...signedOut, "/api/cart": cartOf(line()) });
    renderApp("/checkout");
    expect(await screen.findByRole("button", { name: "Sign in" })).toBeInTheDocument();
  });

  it("shows the server's totals, with shipping and the free-shipping hint", async () => {
    mockApi({ ...signedIn, "/api/cart": cartOf(line()), "/api/checkout/quote": quoteOf(cartOf(line())) });
    renderApp("/checkout");

    expect(await screen.findByLabelText("Subtotal $40.00")).toBeInTheDocument();
    expect(screen.getByLabelText("Shipping $5.00")).toBeInTheDocument();
    expect(screen.getByLabelText("Total $45.00")).toBeInTheDocument();
    expect(screen.getByText("Free shipping from $75.00.")).toBeInTheDocument();
    expect(within(screen.getByRole("list", { name: "Items" })).getByText("Flannel Shirt · M / Red × 2")).toBeInTheDocument();
  });

  it("checks the form before sending anything", async () => {
    const calls = mockApi({ ...signedIn, "/api/cart": cartOf(line()), "/api/checkout/quote": quoteOf(cartOf(line())) });
    const user = userEvent.setup();
    renderApp("/checkout");

    await user.click(await screen.findByRole("button", { name: "Place order · $45.00" }));
    expect(screen.getByText("Enter your full name.")).toBeInTheDocument();
    expect(screen.getByText("Use MM/YY, like 12/28.")).toBeInTheDocument();
    expect(sent(calls, "POST", "/api/orders")).toHaveLength(0);
  });

  it("places the order with an idempotency key and shows it", async () => {
    const calls = mockApi({
      ...signedIn,
      "/api/cart": cartOf(line()),
      "/api/checkout/quote": quoteOf(cartOf(line())),
      "POST /api/orders": { status: 201, body: order() },
      "/api/orders/SF-100001": ok(order()),
    });
    const user = userEvent.setup();
    renderApp("/checkout");

    await fillCheckout(user);
    await user.click(screen.getByRole("button", { name: "Place order · $45.00" }));

    expect(await screen.findByText("Thank you! Your order SF-100001 is placed and paid.")).toBeInTheDocument();
    const [post] = sent(calls, "POST", "/api/orders");
    expect(post.key).toMatch(/^[0-9a-f-]{36}$/);
    expect(post.body).toEqual({
      address: { fullName: "Ana López", line1: "Calle Rosales 12", line2: null, city: "Hermosillo", state: "Sonora", postalCode: "83000", country: "Mexico", phone: "6620000000" },
      payment: { number: "4242 4242 4242 4242", expMonth: 12, expYear: 2030, cvc: "123" },
      expectedTotal: 45,
    });
    // the order emptied the cart, so the badge reloads it
    await waitFor(() => expect(sent(calls, "GET", "/api/cart").length).toBeGreaterThan(1));
  });

  it("shows a decline and uses a new key for the next attempt", async () => {
    const calls = mockApi({
      ...signedIn,
      "/api/cart": cartOf(line()),
      "/api/checkout/quote": quoteOf(cartOf(line())),
      "POST /api/orders": { status: 402, body: { title: "Your card was declined." } },
    });
    const user = userEvent.setup();
    renderApp("/checkout");

    await fillCheckout(user, "4000 0000 0000 0002");
    await user.click(screen.getByRole("button", { name: "Place order · $45.00" }));
    expect(await screen.findByText("Your card was declined.")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Place order · $45.00" }));
    await waitFor(() => expect(sent(calls, "POST", "/api/orders")).toHaveLength(2));
    const [first, second] = sent(calls, "POST", "/api/orders");
    expect(first.key).not.toBe(second.key);
  });

  it("reloads the totals when they changed on the server", async () => {
    let quotes = 0;
    const calls = mockApi({
      ...signedIn,
      "/api/cart": cartOf(line()),
      "/api/checkout/quote": () => (quotes++ === 0 ? quoteOf(cartOf(line())) : quoteOf(cartOf(line({ unitPrice: 22, lineTotal: 44 })))),
      "POST /api/orders": { status: 409, body: { title: "The total changed to $49.00. Check your order and place it again." } },
    });
    const user = userEvent.setup();
    renderApp("/checkout");

    await fillCheckout(user);
    await user.click(screen.getByRole("button", { name: "Place order · $45.00" }));

    expect(await screen.findByText("The total changed to $49.00. Check your order and place it again.")).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Place order · $49.00" })).toBeInTheDocument();
    expect(sent(calls, "GET", "/api/checkout/quote")).toHaveLength(2);
  });
});

describe("cart to checkout", () => {
  it("links to checkout and tells a guest they'll sign in", async () => {
    mockApi({ ...signedOut, "/api/cart": cartOf(line()) });
    renderApp("/cart");
    expect(await screen.findByRole("link", { name: "Checkout" })).toHaveAttribute("href", "/checkout");
    expect(screen.getByText("You'll sign in or create an account before paying. Your cart comes with you.")).toBeInTheDocument();
  });
});

describe("orders", () => {
  it("lists the customer's orders", async () => {
    mockApi({
      ...signedIn,
      "/api/cart": cartOf(),
      "/api/orders": { items: [{ number: "SF-100002", status: "cancelled", placedAt: "2026-12-08T18:00:00Z", itemCount: 3, total: 65, currency: "USD" }], page: 1, pageSize: 10, totalCount: 1, totalPages: 1 },
    });
    renderApp("/orders");

    const row = (await screen.findByRole("link", { name: "SF-100002" })).closest("tr")!;
    expect(screen.getByRole("link", { name: "SF-100002" })).toHaveAttribute("href", "/orders/SF-100002");
    expect(within(row).getByText("Cancelled")).toBeInTheDocument();
    expect(within(row).getByText("$65.00")).toBeInTheDocument();
  });

  it("has an empty state", async () => {
    mockApi({ ...signedIn, "/api/cart": cartOf(), "/api/orders": { items: [], page: 1, pageSize: 10, totalCount: 0, totalPages: 0 } });
    renderApp("/orders");
    expect(await screen.findByText("No orders yet")).toBeInTheDocument();
  });

  it("shows an order and cancels it after confirming", async () => {
    let cancelled = false;
    const calls = mockApi({
      ...signedIn,
      "/api/cart": cartOf(),
      "/api/orders/SF-100001": () =>
        ok(cancelled
          ? order({ status: "cancelled", canCancel: false, events: [...order().events, { status: "cancelled", at: "2026-12-08T19:00:00Z", note: "Cancelled by the customer. Payment refunded." }] })
          : order()),
      "POST /api/orders/SF-100001/cancel": () => {
        cancelled = true;
        return ok(order({ status: "cancelled", canCancel: false }));
      },
    });
    const user = userEvent.setup();
    renderApp("/orders/SF-100001");

    expect(await screen.findByRole("heading", { name: "Order SF-100001" })).toBeInTheDocument();
    expect(screen.getByText(/Hermosillo, Sonora 83000/)).toBeInTheDocument();
    expect(screen.getByLabelText("Total $45.00")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Cancel order" }));
    const dialog = await screen.findByRole("dialog", { name: "Cancel order SF-100001?" });
    await user.click(within(dialog).getByRole("button", { name: "Cancel order" }));

    expect(await screen.findByText("Order SF-100001 is cancelled. Your payment of $45.00 was refunded.")).toBeInTheDocument();
    expect(await screen.findByText("Cancelled by the customer. Payment refunded.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Cancel order" })).not.toBeInTheDocument();
    expect(sent(calls, "POST", "/api/orders/SF-100001/cancel")).toHaveLength(1);
  });
});
