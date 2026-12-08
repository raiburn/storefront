// Types mirror the C# DTOs in src/Storefront.Api/Inventory/InventoryDtos.cs (camelCase JSON, enums as camelCase strings).
import { useEffect, useState } from "react";
import { apiFetch, HttpError } from "../auth/session";

export type Warehouse = { code: string; name: string; isActive: boolean; isFulfillment: boolean; skus: number; onHand: number };

export type InventoryRow = {
  warehouse: string;
  sku: string;
  product: string;
  variant: string;
  onHand: number;
  reserved: number;
  available: number;
  reorderPoint: number | null;
  isLow: boolean;
};

export type MovementType = "openingBalance" | "receipt" | "issue" | "adjustment" | "transferOut" | "transferIn";
/** The three a person records by hand; transfers have their own form. */
export type ManualMovementType = Extract<MovementType, "receipt" | "issue" | "adjustment">;

export type Movement = {
  id: number;
  warehouse: string;
  sku: string;
  product: string;
  variant: string;
  type: MovementType;
  quantity: number;
  onHandAfter: number;
  reason: string;
  reference: string | null;
  createdAt: string;
  createdBy: string | null;
  transferId: string | null;
};

export type Transfer = { transferId: string; out: Movement; in: Movement };

export type MovementRequest = {
  warehouse: string;
  sku: string;
  type: ManualMovementType;
  quantity?: number;
  countedQuantity?: number;
  reason: string;
  reference?: string;
};

export type TransferRequest = { from: string; to: string; sku: string; quantity: number; reason: string; reference?: string };

export const movementLabels: Record<MovementType, string> = {
  openingBalance: "Opening balance",
  receipt: "Receipt",
  issue: "Issue",
  adjustment: "Adjustment",
  transferOut: "Transfer out",
  transferIn: "Transfer in",
};

/** Builds a query string, leaving out empty values. */
export function query(params: Record<string, string | number | boolean | undefined>) {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== "" && v !== false) q.set(k, String(v));
  const s = q.toString();
  return s ? `?${s}` : "";
}

const post = <T,>(path: string, body: unknown, method = "POST") => apiFetch<T>(path, { method, body: JSON.stringify(body) });

export const inventoryApi = {
  createWarehouse: (code: string, name: string) => post<Warehouse>("/api/warehouses", { code, name }),
  updateWarehouse: (code: string, patch: Partial<Pick<Warehouse, "name" | "isActive" | "isFulfillment">>) =>
    post<Warehouse>(`/api/warehouses/${encodeURIComponent(code)}`, patch, "PATCH"),
  recordMovement: (req: MovementRequest) => post<Movement>("/api/inventory/movements", req),
  transfer: (req: TransferRequest) => post<Transfer>("/api/inventory/transfers", req),
  setReorderPoint: (warehouse: string, sku: string, reorderPoint: number | null) =>
    post<void>("/api/inventory/reorder-point", { warehouse, sku, reorderPoint }, "PUT"),
};

/**
 * The message to show for a failed call: the first field error of a 400 ("A receipt needs a quantity."),
 * otherwise the ProblemDetails title ("Only 2 of X available in MAIN.").
 */
export function problemMessage(e: unknown, fallback: string) {
  if (!(e instanceof HttpError)) return fallback;
  const errors = (e.body as { errors?: Record<string, string[]> } | undefined)?.errors;
  const first = errors && Object.values(errors).flat()[0];
  return first ?? e.message;
}

/** GETs a path and keeps the last good data while a new path loads. `null` path = don't load. */
export function useApi<T>(path: string | null) {
  const [state, setState] = useState<{ data?: T; error?: string }>({});
  const [version, setVersion] = useState(0);

  useEffect(() => {
    if (!path) return;
    const ctrl = new AbortController();
    apiFetch<T>(path, { signal: ctrl.signal }).then(
      (data) => setState({ data }),
      (e: unknown) => {
        if (!ctrl.signal.aborted) setState((s) => ({ ...s, error: problemMessage(e, "Couldn't load") }));
      },
    );
    return () => ctrl.abort();
  }, [path, version]);

  return { data: state.data, error: state.error, reload: () => setVersion((v) => v + 1) };
}
