// Types mirror src/Storefront.Api/Orders/OrderDtos.cs.
import { apiFetch } from "../auth/session";
import type { Cart } from "../cart/api";

export type CheckoutQuote = {
  cart: Cart;
  subtotal: number;
  shippingCost: number;
  total: number;
  currency: string;
  freeShippingFrom: number;
  canPlaceOrder: boolean;
};

export type Address = {
  fullName: string;
  line1: string;
  line2: string | null;
  city: string;
  state: string;
  postalCode: string;
  country: string;
  phone: string;
};

export type CardInput = { number: string; expMonth: number; expYear: number; cvc: string };

export type OrderStatus = "paid" | "shipped" | "cancelled";

export type OrderLine = { sku: string; productName: string; variantName: string; productSlug: string | null; unitPrice: number; quantity: number; lineTotal: number };

export type Order = {
  number: string;
  status: OrderStatus;
  placedAt: string;
  currency: string;
  subtotal: number;
  shippingCost: number;
  total: number;
  itemCount: number;
  lines: OrderLine[];
  address: Address;
  events: { status: OrderStatus; at: string; note: string | null }[];
  shippedAt: string | null;
  carrier: string | null;
  trackingNumber: string | null;
  canCancel: boolean;
};

export type OrderSummary = { number: string; status: OrderStatus; placedAt: string; itemCount: number; total: number; currency: string };

/** Mirrors AdminOrderSummaryDto. */
export type AdminOrderSummary = OrderSummary & { customerEmail: string };

/** Mirrors AdminOrderDto: the customer's view of the order, plus what only the store sees. */
export type AdminOrder = { order: Order; customerEmail: string; warehouse: string; paymentId: string | null; refundId: string | null; canShip: boolean };

export const orderStatuses: OrderStatus[] = ["paid", "shipped", "cancelled"];

export const statusLabel: Record<OrderStatus, string> = { paid: "Paid", shipped: "Shipped", cancelled: "Cancelled" };
export const statusTone = { paid: "info", shipped: "success", cancelled: "neutral" } as const satisfies Record<OrderStatus, string>;

// fixed to en-US like formatPrice, so dates match the rest of the (English) page whatever the browser language
export const formatDate = (iso: string) => new Date(iso).toLocaleDateString("en-US", { year: "numeric", month: "short", day: "numeric" });
export const formatDateTime = (iso: string) => new Date(iso).toLocaleString("en-US", { dateStyle: "medium", timeStyle: "short" });

/** "12/28" → { month: 12, year: 2028 }, or null. */
export function parseExpiry(text: string): { month: number; year: number } | null {
  const m = /^\s*(\d{1,2})\s*\/\s*(\d{2}|\d{4})\s*$/.exec(text);
  if (!m) return null;
  const month = Number(m[1]);
  const year = m[2].length === 2 ? 2000 + Number(m[2]) : Number(m[2]);
  return month >= 1 && month <= 12 ? { month, year } : null;
}

export const ordersApi = {
  /**
   * The key makes the request safe to repeat: the API returns the same order for the same key and charges once.
   * Make a new key per attempt the API has answered, keep it when the request may not have arrived.
   */
  place: (key: string, body: { address: Address; payment: CardInput; expectedTotal: number }) =>
    apiFetch<Order>("/api/orders", { method: "POST", headers: { "Idempotency-Key": key }, body: JSON.stringify(body) }),
  cancel: (number: string) => apiFetch<Order>(`/api/orders/${encodeURIComponent(number)}/cancel`, { method: "POST" }),
};

const adminOrderPath = (number: string) => `/api/admin/orders/${encodeURIComponent(number)}`;

export const adminOrdersApi = {
  ship: (number: string, body: { carrier: string; trackingNumber: string }) =>
    apiFetch<AdminOrder>(`${adminOrderPath(number)}/ship`, { method: "POST", body: JSON.stringify(body) }),
  cancel: (number: string, reason: string) =>
    apiFetch<AdminOrder>(`${adminOrderPath(number)}/cancel`, { method: "POST", body: JSON.stringify({ reason }) }),
};

/** Same limits as the API (StoreDbContext.MaxCarrierLength, MaxTrackingNumberLength, AdminCancelRequest.MaxReasonLength). */
export const limits = { carrier: 50, trackingNumber: 100, reason: 140 } as const;
