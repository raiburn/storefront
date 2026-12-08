// Types mirror src/Storefront.Api/Carts/CartDtos.cs. The guest cart cookie is HttpOnly: the browser sends it, JS never sees it.
import { apiFetch } from "../auth/session";

export type CartProblem = "unavailable" | "outOfStock" | "notEnoughStock";

export type CartLine = {
  sku: string;
  productName: string;
  productSlug: string;
  variantName: string;
  imageUrl: string | null;
  unitPrice: number;
  quantity: number;
  lineTotal: number;
  available: number;
  problem: CartProblem | null;
  previousPrice: number | null;
};

export type Cart = { items: CartLine[]; itemCount: number; subtotal: number; hasProblems: boolean };

export const emptyCart: Cart = { items: [], itemCount: 0, subtotal: 0, hasProblems: false };

/** The most of one variant a cart line holds (StoreDbContext.MaxCartQuantity). */
export const MAX_PER_LINE = 10;

const send = (path: string, method: string, body?: unknown) =>
  apiFetch<Cart>(path, { method, body: body === undefined ? undefined : JSON.stringify(body) });

export const cartApi = {
  get: (signal?: AbortSignal) => apiFetch<Cart>("/api/cart", { signal }),
  add: (sku: string, quantity: number) => send("/api/cart/items", "POST", { sku, quantity }),
  setQuantity: (sku: string, quantity: number) => send(`/api/cart/items/${encodeURIComponent(sku)}`, "PUT", { quantity }),
  remove: (sku: string) => send(`/api/cart/items/${encodeURIComponent(sku)}`, "DELETE"),
  clear: () => send("/api/cart", "DELETE"),
};

export const problemText = (line: CartLine): string | null => {
  switch (line.problem) {
    case "unavailable":
      return "No longer sold. Remove it to continue.";
    case "outOfStock":
      return "Out of stock right now.";
    case "notEnoughStock":
      return `Only ${line.available} left. Lower the quantity to continue.`;
    default:
      return null;
  }
};
