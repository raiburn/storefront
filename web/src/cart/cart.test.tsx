import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { authFor, customer, mockApi, renderApp, type Call } from "../test/render";
import type { ProductDetail } from "../catalog/api";
import type { Cart, CartLine } from "./api";

const signedOut = { "POST /api/auth/refresh": { status: 401 } };

const shirt: ProductDetail = {
  id: 3, name: "Flannel Shirt", slug: "flannel-shirt", description: "Brushed flannel.", imageUrl: null,
  category: { id: 2, name: "Shirts", slug: "shirts", productCount: 0 },
  variants: [{ id: 11, sku: "SHT-FLN-M-RED", name: "M / Red", price: 49, stock: 3 }],
};

const line = (over: Partial<CartLine> = {}): CartLine => ({
  sku: "SHT-FLN-M-RED", productName: "Flannel Shirt", productSlug: "flannel-shirt", variantName: "M / Red", imageUrl: null,
  unitPrice: 49, quantity: 2, lineTotal: 98, available: 20, problem: null, previousPrice: null, ...over,
});

const cartOf = (...items: CartLine[]): Cart => ({
  items,
  itemCount: items.reduce((n, l) => n + l.quantity, 0),
  subtotal: items.filter((l) => !l.problem).reduce((n, l) => n + l.lineTotal, 0),
  hasProblems: items.some((l) => l.problem),
});
const empty = cartOf();

const sent = (calls: Call[], method: string, url: string) => calls.filter((c) => c.method === method && c.url === url).at(-1);

afterEach(() => vi.unstubAllGlobals());

describe("add to cart", () => {
  it("adds the chosen variant and quantity, updates the badge and offers the cart", async () => {
    const calls = mockApi({ ...signedOut, "/api/products/flannel-shirt": shirt, "/api/cart": empty, "POST /api/cart/items": cartOf(line({ quantity: 2 })) });
    const user = userEvent.setup();
    renderApp("/products/flannel-shirt");

    await screen.findByRole("heading", { name: "Flannel Shirt" });
    await user.click(screen.getByRole("button", { name: "Increase" }));
    await user.click(screen.getByRole("button", { name: "Add to cart" }));

    await waitFor(() => expect(sent(calls, "POST", "/api/cart/items")?.body).toEqual({ sku: "SHT-FLN-M-RED", quantity: 2 }));
    expect(await screen.findByRole("status", { name: "2 items in cart" })).toBeInTheDocument();
    expect(screen.getByText("Added 2 × Flannel Shirt (M / Red) to your cart.")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "View cart" })).toBeInTheDocument();
  });

  it("can't pick more than is in stock", async () => {
    mockApi({ ...signedOut, "/api/products/flannel-shirt": shirt, "/api/cart": empty });
    const user = userEvent.setup();
    renderApp("/products/flannel-shirt");

    await screen.findByRole("heading", { name: "Flannel Shirt" });
    for (let i = 0; i < 5; i++) await user.click(screen.getByRole("button", { name: "Increase" }));
    expect(screen.getByRole("spinbutton", { name: "Quantity" })).toHaveValue("3");
  });

  it("shows the API's reason when it can't add", async () => {
    mockApi({
      ...signedOut,
      "/api/products/flannel-shirt": shirt,
      "/api/cart": empty,
      "POST /api/cart/items": { status: 409, body: { title: "A cart line holds at most 10. You already have 9 of SHT-FLN-M-RED." } },
    });
    const user = userEvent.setup();
    renderApp("/products/flannel-shirt");

    await user.click(await screen.findByRole("button", { name: "Add to cart" }));
    expect(await screen.findByText("A cart line holds at most 10. You already have 9 of SHT-FLN-M-RED.")).toBeInTheDocument();
  });
});

describe("cart page", () => {
  it("is empty with a way back to the shop", async () => {
    mockApi({ ...signedOut, "/api/cart": empty });
    renderApp("/cart");
    expect(await screen.findByText("Your cart is empty")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Continue shopping" })).toHaveAttribute("href", "/");
  });

  it("lists lines with the subtotal, problems and changed prices", async () => {
    mockApi({
      ...signedOut,
      "/api/cart": cartOf(
        line({ quantity: 2, lineTotal: 98, previousPrice: 55 }),
        line({ sku: "SHT-FLN-L-GRN", variantName: "L / Green", quantity: 3, lineTotal: 147, available: 1, problem: "notEnoughStock" }),
      ),
    });
    renderApp("/cart");

    const red = await screen.findByRole("listitem", { name: "Flannel Shirt, M / Red" });
    expect(within(red).getByText(/\$49\.00 each \(was \$55\.00\)/)).toBeInTheDocument();
    const green = screen.getByRole("listitem", { name: "Flannel Shirt, L / Green" });
    expect(within(green).getByText("Only 1 left. Lower the quantity to continue.")).toBeInTheDocument();
    expect(screen.getByText("Some items need your attention before checkout.")).toBeInTheDocument();
    // the subtotal comes from the server and leaves out the problem line
    expect(screen.getByLabelText("Subtotal $98.00")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Checkout" })).toBeDisabled();
  });

  it("changes a quantity and removes a line", async () => {
    const calls = mockApi({
      ...signedOut,
      "/api/cart": cartOf(line()),
      "PUT /api/cart/items/SHT-FLN-M-RED": cartOf(line({ quantity: 3, lineTotal: 147 })),
      "DELETE /api/cart/items/SHT-FLN-M-RED": empty,
    });
    const user = userEvent.setup();
    renderApp("/cart");

    const row = await screen.findByRole("listitem", { name: "Flannel Shirt, M / Red" });
    await user.click(within(row).getByRole("button", { name: "Increase" }));
    await waitFor(() => expect(sent(calls, "PUT", "/api/cart/items/SHT-FLN-M-RED")?.body).toEqual({ quantity: 3 }));
    expect(await screen.findByLabelText("Subtotal $147.00")).toBeInTheDocument();

    await user.click(within(screen.getByRole("listitem", { name: "Flannel Shirt, M / Red" })).getByRole("button", { name: "Remove Flannel Shirt M / Red" }));
    expect(await screen.findByText("Your cart is empty")).toBeInTheDocument();
  });
});

describe("cart and sign-in", () => {
  it("loads the customer's cart with their token once the session is known", async () => {
    const calls = mockApi({ "POST /api/auth/refresh": authFor(customer), "/api/cart": cartOf(line()) });
    renderApp("/cart");

    await screen.findByRole("listitem", { name: "Flannel Shirt, M / Red" });
    const cartCalls = calls.filter((c) => c.url === "/api/cart");
    expect(cartCalls).toHaveLength(1); // not once as a guest and again as the customer
    expect(cartCalls[0].auth).toBe("Bearer token-u1");
  });

  it("tells the shopper when merging carts capped a line", async () => {
    mockApi({
      ...signedOut,
      "/api/cart": empty,
      "POST /api/auth/login": { ...authFor(customer), cartNotes: ["SHT-FLN-M-RED: kept 10 of the 12 from both carts (10 is the most per line)."] },
      "/api/products": { items: [], page: 1, pageSize: 12, totalCount: 0, totalPages: 0 },
      "/api/categories": [],
    });
    const user = userEvent.setup();
    renderApp("/signin");

    await user.type(await screen.findByLabelText("Email"), "ana@example.com");
    await user.type(screen.getByLabelText("Password"), "correct-horse");
    await user.click(screen.getByRole("button", { name: "Sign in" }));

    expect(await screen.findByText("SHT-FLN-M-RED: kept 10 of the 12 from both carts (10 is the most per line).")).toBeInTheDocument();
  });
});
