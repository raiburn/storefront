import type { Order } from "../orders/api";

/** A paid order with one line, for tests. */
export const order = (over: Partial<Order> = {}): Order => ({
  number: "SF-100001", status: "paid", placedAt: "2026-12-08T18:00:00Z", currency: "USD",
  subtotal: 40, shippingCost: 5, total: 45, itemCount: 2,
  lines: [{ sku: "SHT-FLN-M-RED", productName: "Flannel Shirt", variantName: "M / Red", productSlug: "flannel-shirt", unitPrice: 20, quantity: 2, lineTotal: 40 }],
  address: { fullName: "Ana López", line1: "Calle Rosales 12", line2: null, city: "Hermosillo", state: "Sonora", postalCode: "83000", country: "Mexico", phone: "6620000000" },
  events: [{ status: "paid", at: "2026-12-08T18:00:00Z", note: "Order placed and paid." }],
  shippedAt: null, carrier: null, trackingNumber: null,
  canCancel: true,
  ...over,
});

/** Orders have a `status` field, which mockApi would read as an HTTP status: wrap them. */
export const ok = (body: Order) => ({ status: 200, body });
