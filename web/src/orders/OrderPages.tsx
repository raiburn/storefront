import { useState, type ReactNode } from "react";
import { useLocation, useParams } from "react-router";
import { Alert, Badge, Button, Card, Dialog, Divider, EmptyState, Link, Pagination, Skeleton, Stack, Table, Text, Timeline, useToast } from "@stylhero/ui";
import { Receipt } from "lucide-react";
import type { Paged } from "../catalog/api";
import { formatPrice } from "../catalog/api";
import { problemMessage, useApi } from "../inventory/api";
import { SummaryRow } from "./SummaryRow";
import { formatDate, formatDateTime, ordersApi, statusLabel, statusTone, type Order, type OrderSummary } from "./api";

export function OrdersPage() {
  const [page, setPage] = useState(1);
  const { data, error } = useApi<Paged<OrderSummary>>(`/api/orders?page=${page}&pageSize=10`);

  return (
    <Stack gap={6}>
      <Text variant="h1">Your orders</Text>
      {error && <Alert tone="danger">{error}</Alert>}
      {!data && !error && <Skeleton variant="rect" height={200} />}
      {data && data.totalCount === 0 && (
        <EmptyState icon={<Receipt size={32} aria-hidden />} title="No orders yet" action={<Button href="/">Start shopping</Button>}>
          Orders you place show up here.
        </EmptyState>
      )}
      {data && data.totalCount > 0 && (
        <>
          <Table>
            <thead>
              <tr>
                <th scope="col">Order</th>
                <th scope="col">Placed</th>
                <th scope="col">Status</th>
                <th scope="col" style={{ textAlign: "end" }}>Items</th>
                <th scope="col" style={{ textAlign: "end" }}>Total</th>
              </tr>
            </thead>
            <tbody>
              {data.items.map((o) => (
                <tr key={o.number}>
                  <td>
                    <Link href={`/orders/${o.number}`}>{o.number}</Link>
                  </td>
                  <td>{formatDate(o.placedAt)}</td>
                  <td>
                    <Badge tone={statusTone[o.status]}>{statusLabel[o.status]}</Badge>
                  </td>
                  <td style={{ textAlign: "end" }}>{o.itemCount}</td>
                  <td style={{ textAlign: "end" }}>{formatPrice(o.total)}</td>
                </tr>
              ))}
            </tbody>
          </Table>
          {data.totalPages > 1 && <Pagination page={data.page} count={data.totalPages} onPageChange={setPage} />}
        </>
      )}
    </Stack>
  );
}

export function OrderPage() {
  const { number = "" } = useParams();
  const placed = (useLocation().state as { placed?: boolean } | null)?.placed;
  const { data: order, error, reload } = useApi<Order>(`/api/orders/${encodeURIComponent(number)}`);
  const [confirming, setConfirming] = useState(false);

  if (error) return <Alert tone="danger">{error}</Alert>;
  if (!order) return <Skeleton variant="rect" height={320} />;

  return (
    <Stack gap={6}>
      {placed && order.status === "paid" && (
        <Alert tone="success">Thank you! Your order {order.number} is placed and paid.</Alert>
      )}
      <Stack direction="row" gap={3} align="center" wrap>
        <Text variant="h1">Order {order.number}</Text>
        <Badge tone={statusTone[order.status]}>{statusLabel[order.status]}</Badge>
      </Stack>
      <Text tone="muted">Placed {formatDate(order.placedAt)}</Text>

      <OrderDetails
        order={order}
        side={
          order.canCancel && (
            <Button variant="secondary" onClick={() => setConfirming(true)}>
              Cancel order
            </Button>
          )
        }
      />

      <Stack direction="row">
        <Button variant="ghost" href="/orders">All orders</Button>
      </Stack>

      {confirming && <CancelDialog order={order} onClose={() => setConfirming(false)} onCancelled={reload} />}
    </Stack>
  );
}

/**
 * The order itself (items, totals, address, shipment, timeline), shared by the customer's order page and the
 * admin's. `side` goes under the timeline: the customer's cancel button, the admin's actions.
 */
export function OrderDetails({ order, side }: { order: Order; side?: ReactNode }) {
  const a = order.address;
  return (
    <Stack direction="row" gap={6} wrap align="start">
      <Card title="Items" titleAs="h2" style={{ flex: "2 1 420px", minWidth: 0 }}>
        <Stack gap={3}>
          <Stack gap={2} role="list" aria-label="Items in this order">
            {order.lines.map((l) => (
              <Stack key={l.sku} direction="row" justify="space-between" gap={3} role="listitem">
                <Stack gap={1}>
                  {l.productSlug ? <Link href={`/products/${l.productSlug}`} tone="ink">{l.productName}</Link> : <Text>{l.productName}</Text>}
                  <Text tone="muted" variant="small">
                    {l.variantName} · {formatPrice(l.unitPrice)} × {l.quantity}
                  </Text>
                </Stack>
                <Text>{formatPrice(l.lineTotal)}</Text>
              </Stack>
            ))}
          </Stack>
          <Divider />
          <SummaryRow label="Subtotal" value={formatPrice(order.subtotal)} />
          <SummaryRow label="Shipping" value={order.shippingCost === 0 ? "Free" : formatPrice(order.shippingCost)} />
          <SummaryRow label="Total" value={formatPrice(order.total)} strong />
        </Stack>
      </Card>

      <Stack gap={6} style={{ flex: "1 1 280px" }}>
        <Card title="Shipping to" titleAs="h2">
          <Text as="address" style={{ fontStyle: "normal" }}>
            {a.fullName}
            <br />
            {a.line1}
            {a.line2 && (
              <>
                <br />
                {a.line2}
              </>
            )}
            <br />
            {a.city}, {a.state} {a.postalCode}
            <br />
            {a.country}
            <br />
            {a.phone}
          </Text>
        </Card>
        {order.status === "shipped" && order.shippedAt && (
          <Card title="Shipment" titleAs="h2">
            <Stack gap={2}>
              <SummaryRow label="Shipped" value={formatDate(order.shippedAt)} />
              {order.carrier && <SummaryRow label="Carrier" value={order.carrier} />}
              {order.trackingNumber && <SummaryRow label="Tracking number" value={order.trackingNumber} />}
            </Stack>
          </Card>
        )}
        <Card title="History" titleAs="h2">
          <Timeline
            events={order.events.map((e) => ({
              title: statusLabel[e.status],
              description: e.note ?? undefined,
              time: formatDateTime(e.at),
              tone: e.status === "cancelled" ? "danger" : e.status === "shipped" ? "success" : "primary",
            }))}
          />
        </Card>
        {side}
      </Stack>
    </Stack>
  );
}

function CancelDialog({ order, onClose, onCancelled }: { order: Order; onClose: () => void; onCancelled: () => void }) {
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const cancel = async () => {
    setBusy(true);
    setError(null);
    try {
      await ordersApi.cancel(order.number);
      toast({ message: `Order ${order.number} is cancelled. Your payment of ${formatPrice(order.total)} was refunded.`, tone: "success" });
      onClose();
      onCancelled();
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
      title={`Cancel order ${order.number}?`}
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Keep order</Button>
          <Button variant="danger" onClick={cancel} loading={busy}>Cancel order</Button>
        </>
      }
    >
      <Stack gap={3}>
        {error && <Alert tone="danger">{error}</Alert>}
        <Text>You'll get {formatPrice(order.total)} back on your card. This can't be undone.</Text>
      </Stack>
    </Dialog>
  );
}
