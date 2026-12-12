import { useEffect, useState } from "react";
import { useParams, useSearchParams } from "react-router";
import { Alert, Badge, Button, Card, Dialog, EmptyState, Input, Link, Pagination, Select, Skeleton, Stack, Table, Text, useToast } from "@stylhero/ui";
import { Receipt, Search, Truck, X } from "lucide-react";
import type { Paged } from "../catalog/api";
import { formatPrice } from "../catalog/api";
import { problemMessage, useApi } from "../inventory/api";
import { OrderDetails } from "../orders/OrderPages";
import { SummaryRow } from "../orders/SummaryRow";
import {
  adminOrdersApi,
  disputeLabel,
  formatDate,
  limits,
  orderStatuses,
  statusLabel,
  statusTone,
  type AdminOrder,
  type AdminOrderSummary,
  type OrderStatus,
} from "../orders/api";

const PAGE_SIZE = 20;

/** Every customer's orders. The filters live in the URL (?status=paid&q=ana&page=2), so a view can be linked and Back works. */
export function AdminOrdersPage() {
  const [params, setParams] = useSearchParams();
  const status = (orderStatuses as string[]).includes(params.get("status") ?? "") ? (params.get("status") as OrderStatus) : "";
  const q = params.get("q") ?? "";
  const page = Math.max(1, Number(params.get("page")) || 1);
  const [search, setSearch] = useState(q);

  /** Sets some filters; any change but the page goes back to page 1. Empty values leave the URL. */
  const update = (next: { status?: string; q?: string; page?: number }) =>
    setParams((p) => {
      const out = new URLSearchParams(p);
      for (const [k, v] of Object.entries(next)) {
        if (v === "" || v === 1 || v === undefined) out.delete(k);
        else out.set(k, String(v));
      }
      if (next.page === undefined) out.delete("page");
      return out;
    });

  // typing waits 300 ms before it touches the URL (and the API)
  useEffect(() => {
    if (search.trim() === q) return;
    const t = setTimeout(() => update({ q: search.trim() }), 300);
    return () => clearTimeout(t);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `update` is recreated every render; `search` and `q` are what matter
  }, [search, q]);

  const api = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE) });
  if (status) api.set("status", status);
  if (q) api.set("q", q);
  const { data, error } = useApi<Paged<AdminOrderSummary>>(`/api/admin/orders?${api}`);

  return (
    <Stack gap={6}>
      <Text variant="h1">Orders</Text>
      <Stack direction="row" gap={3} wrap align="end">
        <Select label="Status" value={status} onChange={(e) => update({ status: e.target.value })}>
          <option value="">All</option>
          {orderStatuses.map((s) => (
            <option key={s} value={s}>
              {statusLabel[s]}
            </option>
          ))}
        </Select>
        <div style={{ flex: "1 1 260px" }}>
          <Input label="Search" type="search" value={search} onChange={(e) => setSearch(e.target.value)} start={<Search size={16} aria-hidden />} placeholder="Order number or customer email" />
        </div>
      </Stack>
      {error && <Alert tone="danger">{error}</Alert>}
      {!data && !error && <Skeleton variant="rect" height={200} />}
      {data && data.totalCount === 0 && (
        <EmptyState icon={<Receipt size={32} aria-hidden />} title={status || q ? "No orders match" : "No orders yet"}>
          {status || q ? "Try another status or search." : "Orders customers place show up here."}
        </EmptyState>
      )}
      {data && data.totalCount > 0 && (
        <>
          <div style={{ overflowX: "auto" }}>
            <Table>
              <thead>
                <tr>
                  <th scope="col">Order</th>
                  <th scope="col">Placed</th>
                  <th scope="col">Customer</th>
                  <th scope="col">Status</th>
                  <th scope="col" style={{ textAlign: "end" }}>Items</th>
                  <th scope="col" style={{ textAlign: "end" }}>Total</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((o) => (
                  <tr key={o.number}>
                    <td>
                      <Link href={`/admin/orders/${o.number}`}>{o.number}</Link>
                    </td>
                    <td>{formatDate(o.placedAt)}</td>
                    <td>{o.customerEmail}</td>
                    <td>
                      <Stack direction="row" gap={2} wrap>
                        <Badge tone={statusTone[o.status]}>{statusLabel[o.status]}</Badge>
                        {o.disputeOpen && <Badge tone="danger">Disputed</Badge>}
                      </Stack>
                    </td>
                    <td style={{ textAlign: "end" }}>{o.itemCount}</td>
                    <td style={{ textAlign: "end" }}>{formatPrice(o.total)}</td>
                  </tr>
                ))}
              </tbody>
            </Table>
          </div>
          {data.totalPages > 1 && <Pagination page={data.page} count={data.totalPages} onPageChange={(p) => update({ page: p })} />}
        </>
      )}
    </Stack>
  );
}

/** One order as the store sees it: the customer's view plus customer, almacén, payment, and the ship/cancel actions. */
export function AdminOrderPage() {
  const { number = "" } = useParams();
  const { data, error, reload } = useApi<AdminOrder>(`/api/admin/orders/${encodeURIComponent(number)}`);
  const [dialog, setDialog] = useState<"ship" | "cancel" | null>(null);

  if (error) return <Alert tone="danger">{error}</Alert>;
  if (!data) return <Skeleton variant="rect" height={320} />;

  const { order } = data;
  return (
    <Stack gap={6}>
      <Stack direction="row" gap={3} align="center" wrap>
        <Text variant="h1">Order {order.number}</Text>
        <Badge tone={statusTone[order.status]}>{statusLabel[order.status]}</Badge>
      </Stack>
      <Text tone="muted">Placed {formatDate(order.placedAt)}</Text>

      {data.disputeOpen && (
        <Alert tone="danger" title={`This payment is disputed (${disputeLabel(data.disputeStatus!)})`}>
          <Stack gap={2}>
            <Text>The customer's bank is holding the money. Don't ship or cancel until the dispute is resolved; respond to it in Stripe.</Text>
            {data.disputeUrl && (
              <Link href={data.disputeUrl} external>
                Open the dispute in Stripe
              </Link>
            )}
          </Stack>
        </Alert>
      )}
      {data.refundFailure && (
        <Alert tone="danger" title="The refund failed">
          Stripe couldn't return the money ({disputeLabel(data.refundFailure)}). Refund the customer another way and note it on the order.
        </Alert>
      )}

      <OrderDetails
        order={order}
        side={
          <>
            <Card title="Store" titleAs="h2">
              <Stack gap={2}>
                <SummaryRow label="Customer" value={data.customerEmail} />
                <SummaryRow label="Almacén" value={data.warehouse} />
                {data.paymentId && <SummaryRow label="Payment" value={data.paymentId} />}
                {data.paymentUrl && (
                  <Link href={data.paymentUrl} external>
                    Open the payment in Stripe
                  </Link>
                )}
                {data.refundId && <SummaryRow label="Refund" value={data.refundId} />}
                {data.disputeStatus && !data.disputeOpen && <SummaryRow label="Dispute" value={disputeLabel(data.disputeStatus)} />}
              </Stack>
            </Card>
            {(data.canShip || order.canCancel) && (
              <Stack direction="row" gap={3} wrap>
                {data.canShip && (
                  <Button onClick={() => setDialog("ship")}>
                    <Truck size={16} aria-hidden /> Mark shipped
                  </Button>
                )}
                {order.canCancel && (
                  <Button variant="danger" onClick={() => setDialog("cancel")}>
                    <X size={16} aria-hidden /> Cancel order
                  </Button>
                )}
              </Stack>
            )}
          </>
        }
      />

      <Stack direction="row">
        <Button variant="ghost" href="/admin/orders">All orders</Button>
      </Stack>

      {dialog === "ship" && <ShipDialog data={data} onClose={() => setDialog(null)} onDone={reload} />}
      {dialog === "cancel" && <StoreCancelDialog data={data} onClose={() => setDialog(null)} onDone={reload} />}
    </Stack>
  );
}

type DialogProps = { data: AdminOrder; onClose: () => void; onDone: () => void };

function ShipDialog({ data, onClose, onDone }: DialogProps) {
  const toast = useToast();
  const [carrier, setCarrier] = useState("");
  const [trackingNumber, setTrackingNumber] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const { number, itemCount } = data.order;

  const ship = async () => {
    setBusy(true);
    setError(null);
    try {
      await adminOrdersApi.ship(number, { carrier, trackingNumber });
      toast({ message: `Order ${number} is shipped. ${itemCount} ${itemCount === 1 ? "item" : "items"} left ${data.warehouse}.`, tone: "success" });
      onClose();
      onDone();
    } catch (e) {
      setError(problemMessage(e, "Couldn't ship the order. Try again."));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={`Ship order ${number}?`}
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Not yet</Button>
          <Button onClick={ship} loading={busy}>Mark shipped</Button>
        </>
      }
    >
      <Stack gap={3}>
        {error && <Alert tone="danger">{error}</Alert>}
        <Text>
          The reserved stock leaves {data.warehouse} as an issue in the ledger, and the customer sees the order as shipped.
        </Text>
        <Input label="Carrier (optional)" value={carrier} onChange={(e) => setCarrier(e.target.value)} maxLength={limits.carrier} placeholder="e.g. DHL" />
        <Input label="Tracking number (optional)" value={trackingNumber} onChange={(e) => setTrackingNumber(e.target.value)} maxLength={limits.trackingNumber} />
      </Stack>
    </Dialog>
  );
}

function StoreCancelDialog({ data, onClose, onDone }: DialogProps) {
  const toast = useToast();
  const [reason, setReason] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [missing, setMissing] = useState(false);
  const { number, total } = data.order;

  const cancel = async () => {
    if (!reason.trim()) {
      setMissing(true);
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await adminOrdersApi.cancel(number, reason.trim());
      toast({ message: `Order ${number} is cancelled and ${formatPrice(total)} was refunded.`, tone: "success" });
      onClose();
      onDone();
    } catch (e) {
      setError(problemMessage(e, "Couldn't cancel the order. Try again."));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={`Cancel order ${number}?`}
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Keep order</Button>
          <Button variant="danger" onClick={cancel} loading={busy}>Cancel order</Button>
        </>
      }
    >
      <Stack gap={3}>
        {error && <Alert tone="danger">{error}</Alert>}
        <Text>
          The reserved stock goes back to available and the customer gets {formatPrice(total)} back. The reason shows on their order.
        </Text>
        <Input
          label="Reason"
          value={reason}
          onChange={(e) => (setReason(e.target.value), setMissing(false))}
          maxLength={limits.reason}
          error={missing ? "Say why the store is cancelling." : undefined}
          placeholder="e.g. Damaged at packing"
          required
        />
      </Stack>
    </Dialog>
  );
}
