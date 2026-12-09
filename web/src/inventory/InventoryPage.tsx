import { useEffect, useState, type ReactNode } from "react";
import { useSearchParams } from "react-router";
import {
  Alert,
  Badge,
  Button,
  Checkbox,
  Dialog,
  Drawer,
  EmptyState,
  Input,
  NumberInput,
  Pagination,
  Select,
  Skeleton,
  Stack,
  Switch,
  Table,
  Tabs,
  Text,
  Timeline,
  useToast,
} from "@stylhero/ui";
import { ArrowLeftRight, Plus, Search } from "lucide-react";
import type { Paged } from "../catalog/api";
import {
  inventoryApi,
  movementLabels,
  problemMessage,
  query,
  useApi,
  type InventoryRow,
  type ManualMovementType,
  type Movement,
  type Warehouse,
} from "./api";

const PAGE_SIZE = 25;

/** The admin's inventory: stock per almacén, the almacenes themselves, and the movement ledger. */
export function InventoryPage() {
  const warehouses = useApi<Warehouse[]>("/api/warehouses");
  // bumped after any stock change so every tab reloads
  const [changes, setChanges] = useState(0);
  const changed = () => {
    setChanges((c) => c + 1);
    warehouses.reload();
  };

  const list = warehouses.data ?? [];
  return (
    <Stack gap={6}>
      <Text variant="h1">Inventory</Text>
      {warehouses.error && <Alert tone="danger">{warehouses.error}</Alert>}
      <Tabs
        label="Inventory sections"
        defaultValue="stock"
        items={[
          { id: "stock", label: "Stock", content: <StockPanel warehouses={list} changes={changes} onChanged={changed} /> },
          { id: "warehouses", label: "Almacenes", content: <WarehousesPanel warehouses={warehouses.data} onChanged={changed} /> },
          { id: "movements", label: "Movements", content: <MovementsPanel warehouses={list} changes={changes} /> },
        ]}
      />
    </Stack>
  );
}

// ---------------- stock (existencias) ----------------

type DrawerTarget = { warehouse: string; sku: string; reorderPoint: number | null } | "new";

function StockPanel({ warehouses, changes, onChanged }: { warehouses: Warehouse[]; changes: number; onChanged: () => void }) {
  const [warehouse, setWarehouse] = useState("");
  // /admin/inventory?sku=JKT-CNV-M-BRN (linked from the product editor) starts filtered to that SKU
  const [initialSku] = useSearchParams();
  const [search, setSearch] = useState(() => initialSku.get("sku") ?? "");
  const [term, setTerm] = useState(search);
  const [lowStock, setLowStock] = useState(false);
  const [page, setPage] = useState(1);
  const [drawer, setDrawer] = useState<DrawerTarget | null>(null);
  const [transferOpen, setTransferOpen] = useState(false);

  // wait for a pause in typing before searching
  useEffect(() => {
    const t = setTimeout(() => setTerm(search.trim()), 300);
    return () => clearTimeout(t);
  }, [search]);

  const path = `/api/inventory${query({ warehouse, search: term, lowStock, page, pageSize: PAGE_SIZE, v: changes })}`;
  const { data, error } = useApi<Paged<InventoryRow>>(path);

  return (
    <Stack gap={4} style={{ paddingTop: 16 }}>
      <Stack direction="row" gap={3} wrap align="end">
        <WarehouseSelect label="Almacén" warehouses={warehouses} value={warehouse} onChange={(w) => (setWarehouse(w), setPage(1))} allowAll />
        <Input label="Search" type="search" value={search} onChange={(e) => (setSearch(e.target.value), setPage(1))} start={<Search size={16} aria-hidden />} placeholder="SKU or product" />
        <Checkbox label="Low stock only" checked={lowStock} onChange={(e) => (setLowStock(e.target.checked), setPage(1))} />
        <Stack direction="row" gap={2} style={{ marginInlineStart: "auto" }}>
          <Button variant="secondary" onClick={() => setTransferOpen(true)}>
            <ArrowLeftRight size={16} aria-hidden /> Transfer
          </Button>
          <Button onClick={() => setDrawer("new")}>
            <Plus size={16} aria-hidden /> Record movement
          </Button>
        </Stack>
      </Stack>

      {error && <Alert tone="danger">{error}</Alert>}
      {!data ? (
        !error && <Skeleton variant="rect" height={200} />
      ) : data.items.length === 0 ? (
        <EmptyState title={lowStock ? "Nothing is low on stock" : "No stock matches"}>Record a receipt to put units in an almacén.</EmptyState>
      ) : (
        <>
          <Scroll>
            <Table>
              <thead>
                <tr>
                  <th scope="col">Almacén</th>
                  <th scope="col">SKU</th>
                  <th scope="col">Product</th>
                  <th scope="col" style={{ textAlign: "end" }}>On hand</th>
                  <th scope="col" style={{ textAlign: "end" }}>Reserved</th>
                  <th scope="col" style={{ textAlign: "end" }}>Available</th>
                  <th scope="col" style={{ textAlign: "end" }}>Reorder at</th>
                  <th scope="col"><span className="sh-visually-hidden">Actions</span></th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((r) => (
                  <tr key={`${r.warehouse}/${r.sku}`}>
                    <td>{r.warehouse}</td>
                    <td><code>{r.sku}</code></td>
                    <td>
                      {r.product} <Text as="span" tone="muted">· {r.variant}</Text>
                    </td>
                    <td style={{ textAlign: "end" }}>{r.onHand}</td>
                    <td style={{ textAlign: "end" }}>{r.reserved}</td>
                    <td style={{ textAlign: "end" }}>
                      <Stack direction="row" gap={2} justify="end" align="center">
                        {r.isLow && <Badge tone="warning">Low</Badge>}
                        {r.available}
                      </Stack>
                    </td>
                    <td style={{ textAlign: "end" }}>{r.reorderPoint ?? "—"}</td>
                    <td>
                      <Button variant="ghost" size="sm" onClick={() => setDrawer({ warehouse: r.warehouse, sku: r.sku, reorderPoint: r.reorderPoint })} aria-label={`Move stock: ${r.sku} in ${r.warehouse}`}>
                        Move
                      </Button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </Table>
          </Scroll>
          <Text tone="muted">{data.totalCount} {data.totalCount === 1 ? "row" : "rows"}</Text>
          {data.totalPages > 1 && <Pagination page={data.page} count={data.totalPages} onPageChange={setPage} />}
        </>
      )}

      {drawer && (
        <MovementDrawer
          target={drawer === "new" ? null : drawer}
          warehouses={warehouses}
          onClose={() => setDrawer(null)}
          onSaved={() => (setDrawer(null), onChanged())}
          onReorderSaved={onChanged}
        />
      )}
      {transferOpen && <TransferDialog warehouses={warehouses} onClose={() => setTransferOpen(false)} onSaved={() => (setTransferOpen(false), onChanged())} />}
    </Stack>
  );
}

const typeHelp: Record<ManualMovementType, string> = {
  receipt: "Units came in (entrada).",
  issue: "Units went out (salida). Can't take more than is available.",
  adjustment: "A physical count (ajuste). Enter how many you counted; the difference is recorded.",
};

/** Records a receipt, issue or adjustment. Opened from a row (almacén and SKU fixed) or blank. */
function MovementDrawer({
  target,
  warehouses,
  onClose,
  onSaved,
  onReorderSaved,
}: {
  target: { warehouse: string; sku: string; reorderPoint: number | null } | null;
  warehouses: Warehouse[];
  onClose: () => void;
  onSaved: () => void;
  onReorderSaved: () => void;
}) {
  const toast = useToast();
  const active = warehouses.filter((w) => w.isActive);
  const [warehouse, setWarehouse] = useState(target?.warehouse ?? active[0]?.code ?? "");
  const [sku, setSku] = useState(target?.sku ?? "");
  const [type, setType] = useState<ManualMovementType>("receipt");
  const [amount, setAmount] = useState(1);
  const [reason, setReason] = useState("");
  const [reference, setReference] = useState("");
  const [reorder, setReorder] = useState(target?.reorderPoint ?? 0);
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const history = useApi<Paged<Movement>>(target ? `/api/inventory/movements${query({ warehouse: target.warehouse, sku: target.sku, pageSize: 5 })}` : null);

  const submit = async () => {
    setError(null);
    setSaving(true);
    try {
      const m = await inventoryApi.recordMovement({
        warehouse,
        sku: sku.trim(),
        type,
        ...(type === "adjustment" ? { countedQuantity: amount } : { quantity: amount }),
        reason: reason.trim(),
        reference: reference.trim() || undefined,
      });
      toast({ message: `${movementLabels[m.type]} saved: ${m.sku} in ${m.warehouse} now has ${m.onHandAfter}.`, tone: "success" });
      onSaved();
    } catch (e) {
      setError(problemMessage(e, "Couldn't save the movement"));
    } finally {
      setSaving(false);
    }
  };

  const saveReorder = async () => {
    if (!target) return;
    setError(null);
    try {
      await inventoryApi.setReorderPoint(target.warehouse, target.sku, reorder);
      toast({ message: `Reorder point for ${target.sku} set to ${reorder}.`, tone: "success" });
      onReorderSaved();
    } catch (e) {
      setError(problemMessage(e, "Couldn't save the reorder point"));
    }
  };

  return (
    <Drawer
      open
      onClose={onClose}
      title={target ? `${target.sku} · ${target.warehouse}` : "Record movement"}
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button onClick={submit} loading={saving} disabled={!sku.trim() || !reason.trim() || !warehouse}>Save movement</Button>
        </>
      }
    >
      <Stack gap={4}>
        {error && <Alert tone="danger">{error}</Alert>}
        {!target && (
          <>
            <WarehouseSelect label="Almacén" warehouses={active} value={warehouse} onChange={setWarehouse} />
            <Input label="SKU" value={sku} onChange={(e) => setSku(e.target.value)} placeholder="e.g. JKT-CNV-M-BRN" />
          </>
        )}
        <Select label="Type" value={type} onChange={(e) => setType(e.target.value as ManualMovementType)} hint={typeHelp[type]}>
          <option value="receipt">Receipt</option>
          <option value="issue">Issue</option>
          <option value="adjustment">Adjustment (count)</option>
        </Select>
        <NumberInput label={type === "adjustment" ? "Counted quantity" : "Quantity"} value={amount} onValueChange={setAmount} min={type === "adjustment" ? 0 : 1} />
        <Input label="Reason" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={200} placeholder="e.g. Supplier delivery" />
        <Input label="Reference" hint="Optional: purchase order, invoice…" value={reference} onChange={(e) => setReference(e.target.value)} maxLength={100} />

        {target && (
          <>
            <Stack gap={1}>
              {/* the hint sits under the row, so the button lines up with the input rather than the hint */}
              <Stack direction="row" gap={2} align="end">
                <NumberInput label="Reorder point" value={reorder} onValueChange={setReorder} min={0} />
                <Button variant="secondary" onClick={saveReorder} aria-label="Save reorder point">Save</Button>
              </Stack>
              <Text variant="small" tone="muted">Shows as low stock at or below this.</Text>
            </Stack>
            <Text variant="h3" as="h3">Recent movements</Text>
            {history.error ? (
              <Alert tone="danger">{history.error}</Alert>
            ) : !history.data ? (
              <Skeleton variant="rect" height={120} />
            ) : history.data.items.length === 0 ? (
              <Text tone="muted">No movements yet.</Text>
            ) : (
              <Timeline
                events={history.data.items.map((m) => ({
                  title: `${movementLabels[m.type]} ${signed(m.quantity)} → ${m.onHandAfter}`,
                  description: [m.reason, m.reference, m.createdBy].filter(Boolean).join(" · "),
                  time: new Date(m.createdAt).toLocaleString(),
                  tone: m.quantity > 0 ? "success" : m.quantity < 0 ? "danger" : "neutral",
                }))}
              />
            )}
          </>
        )}
      </Stack>
    </Drawer>
  );
}

/** Traspaso: moves units from one almacén to another in one step. */
function TransferDialog({ warehouses, onClose, onSaved }: { warehouses: Warehouse[]; onClose: () => void; onSaved: () => void }) {
  const toast = useToast();
  const active = warehouses.filter((w) => w.isActive);
  const [from, setFrom] = useState(active[0]?.code ?? "");
  const [to, setTo] = useState(active[1]?.code ?? "");
  const [sku, setSku] = useState("");
  const [quantity, setQuantity] = useState(1);
  const [reason, setReason] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const submit = async () => {
    setError(null);
    setSaving(true);
    try {
      const t = await inventoryApi.transfer({ from, to, sku: sku.trim(), quantity, reason: reason.trim() });
      toast({ message: `Moved ${quantity} of ${t.in.sku} from ${t.out.warehouse} to ${t.in.warehouse}.`, tone: "success" });
      onSaved();
    } catch (e) {
      setError(problemMessage(e, "Couldn't transfer"));
    } finally {
      setSaving(false);
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title="Transfer stock"
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button onClick={submit} loading={saving} disabled={!sku.trim() || !reason.trim() || !from || !to}>Transfer</Button>
        </>
      }
    >
      <Stack gap={4}>
        {active.length < 2 && <Alert tone="info">You need two active almacenes to transfer. Create one in the Almacenes tab.</Alert>}
        {error && <Alert tone="danger">{error}</Alert>}
        <Stack direction="row" gap={3} wrap>
          <WarehouseSelect label="From" warehouses={active} value={from} onChange={setFrom} />
          <WarehouseSelect label="To" warehouses={active} value={to} onChange={setTo} />
        </Stack>
        <Input label="SKU" value={sku} onChange={(e) => setSku(e.target.value)} />
        <NumberInput label="Quantity" value={quantity} onValueChange={setQuantity} min={1} />
        <Input label="Reason" value={reason} onChange={(e) => setReason(e.target.value)} maxLength={200} placeholder="e.g. Restock the Hermosillo store" />
      </Stack>
    </Dialog>
  );
}

// ---------------- almacenes ----------------

function WarehousesPanel({ warehouses, onChanged }: { warehouses: Warehouse[] | undefined; onChanged: () => void }) {
  const toast = useToast();
  const [creating, setCreating] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const update = async (w: Warehouse, patch: Parameters<typeof inventoryApi.updateWarehouse>[1], done: string) => {
    setError(null);
    try {
      await inventoryApi.updateWarehouse(w.code, patch);
      toast({ message: done, tone: "success" });
      onChanged();
    } catch (e) {
      setError(problemMessage(e, "Couldn't update the almacén"));
    }
  };

  return (
    <Stack gap={4} style={{ paddingTop: 16 }}>
      <Stack direction="row" justify="end">
        <Button onClick={() => setCreating(true)}>
          <Plus size={16} aria-hidden /> New almacén
        </Button>
      </Stack>
      {error && <Alert tone="danger">{error}</Alert>}
      {!warehouses ? (
        <Skeleton variant="rect" height={160} />
      ) : (
        <Scroll>
          <Table>
            <thead>
              <tr>
                <th scope="col">Code</th>
                <th scope="col">Name</th>
                <th scope="col" style={{ textAlign: "end" }}>SKUs in stock</th>
                <th scope="col" style={{ textAlign: "end" }}>Units on hand</th>
                <th scope="col">Online orders</th>
                <th scope="col">Active</th>
              </tr>
            </thead>
            <tbody>
              {warehouses.map((w) => (
                <tr key={w.code}>
                  <td><code>{w.code}</code></td>
                  <td>{w.name}</td>
                  <td style={{ textAlign: "end" }}>{w.skus}</td>
                  <td style={{ textAlign: "end" }}>{w.onHand}</td>
                  <td>
                    {w.isFulfillment ? (
                      <Badge tone="primary">Ships online orders</Badge>
                    ) : (
                      <Button variant="ghost" size="sm" disabled={!w.isActive} onClick={() => update(w, { isFulfillment: true }, `${w.code} now ships online orders.`)} aria-label={`Ship online orders from ${w.code}`}>
                        Ship from here
                      </Button>
                    )}
                  </td>
                  <td>
                    <Switch
                      label={<span className="sh-visually-hidden">Active: {w.code}</span>}
                      checked={w.isActive}
                      disabled={w.isFulfillment}
                      title={w.isFulfillment ? "The almacén that ships online orders must stay active" : undefined}
                      onChange={(e) => update(w, { isActive: e.target.checked }, `${w.code} is now ${e.target.checked ? "active" : "inactive"}.`)}
                    />
                  </td>
                </tr>
              ))}
            </tbody>
          </Table>
        </Scroll>
      )}
      {creating && <CreateWarehouseDialog onClose={() => setCreating(false)} onSaved={() => (setCreating(false), onChanged())} />}
    </Stack>
  );
}

function CreateWarehouseDialog({ onClose, onSaved }: { onClose: () => void; onSaved: () => void }) {
  const toast = useToast();
  const [code, setCode] = useState("");
  const [name, setName] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const submit = async () => {
    setError(null);
    setSaving(true);
    try {
      const w = await inventoryApi.createWarehouse(code, name);
      toast({ message: `Almacén ${w.code} created.`, tone: "success" });
      onSaved();
    } catch (e) {
      setError(problemMessage(e, "Couldn't create the almacén"));
    } finally {
      setSaving(false);
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title="New almacén"
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button onClick={submit} loading={saving} disabled={!code.trim() || !name.trim()}>Create</Button>
        </>
      }
    >
      <Stack gap={4}>
        {error && <Alert tone="danger">{error}</Alert>}
        <Input label="Code" hint="2–20 letters, digits or dashes. Can't be changed or reused." value={code} onChange={(e) => setCode(e.target.value.toUpperCase())} maxLength={20} placeholder="HMO-01" />
        <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} maxLength={100} placeholder="Hermosillo store" />
      </Stack>
    </Dialog>
  );
}

// ---------------- movements (the ledger) ----------------

function MovementsPanel({ warehouses, changes }: { warehouses: Warehouse[]; changes: number }) {
  const [warehouse, setWarehouse] = useState("");
  const [sku, setSku] = useState("");
  const [skuTerm, setSkuTerm] = useState("");
  const [page, setPage] = useState(1);

  useEffect(() => {
    const t = setTimeout(() => setSkuTerm(sku.trim()), 300);
    return () => clearTimeout(t);
  }, [sku]);

  const { data, error } = useApi<Paged<Movement>>(`/api/inventory/movements${query({ warehouse, sku: skuTerm, page, pageSize: PAGE_SIZE, v: changes })}`);

  return (
    <Stack gap={4} style={{ paddingTop: 16 }}>
      <Stack direction="row" gap={3} wrap align="end">
        <WarehouseSelect label="Almacén" warehouses={warehouses} value={warehouse} onChange={(w) => (setWarehouse(w), setPage(1))} allowAll />
        <Input label="SKU" placeholder="Exact SKU" value={sku} onChange={(e) => (setSku(e.target.value), setPage(1))} />
      </Stack>
      {error && <Alert tone="danger">{error}</Alert>}
      {!data ? (
        !error && <Skeleton variant="rect" height={200} />
      ) : data.items.length === 0 ? (
        <EmptyState title="No movements" />
      ) : (
        <>
          <Scroll>
            <Table>
              <thead>
                <tr>
                  <th scope="col">When</th>
                  <th scope="col">Almacén</th>
                  <th scope="col">SKU</th>
                  <th scope="col">Type</th>
                  <th scope="col" style={{ textAlign: "end" }}>Change</th>
                  <th scope="col" style={{ textAlign: "end" }}>On hand after</th>
                  <th scope="col">Reason</th>
                  <th scope="col">By</th>
                </tr>
              </thead>
              <tbody>
                {data.items.map((m) => (
                  <tr key={m.id}>
                    <td>{new Date(m.createdAt).toLocaleString()}</td>
                    <td>{m.warehouse}</td>
                    <td><code>{m.sku}</code></td>
                    <td><Badge tone={m.quantity > 0 ? "success" : m.quantity < 0 ? "danger" : "neutral"}>{movementLabels[m.type]}</Badge></td>
                    <td style={{ textAlign: "end" }}>{signed(m.quantity)}</td>
                    <td style={{ textAlign: "end" }}>{m.onHandAfter}</td>
                    <td>
                      {m.reason}
                      {m.reference && <Text as="span" tone="muted"> · {m.reference}</Text>}
                    </td>
                    <td>{m.createdBy ?? "System"}</td>
                  </tr>
                ))}
              </tbody>
            </Table>
          </Scroll>
          {data.totalPages > 1 && <Pagination page={data.page} count={data.totalPages} onPageChange={setPage} />}
        </>
      )}
    </Stack>
  );
}

// ---------------- small shared pieces ----------------

function WarehouseSelect({ label, warehouses, value, onChange, allowAll = false }: { label: string; warehouses: Warehouse[]; value: string; onChange: (code: string) => void; allowAll?: boolean }) {
  return (
    <Select label={label} value={value} onChange={(e) => onChange(e.target.value)}>
      {allowAll && <option value="">All almacenes</option>}
      {warehouses.map((w) => (
        <option key={w.code} value={w.code}>
          {w.code} · {w.name}
          {w.isActive ? "" : " (inactive)"}
        </option>
      ))}
    </Select>
  );
}

/** Wide tables scroll sideways on a phone instead of squashing. */
function Scroll({ children }: { children: ReactNode }) {
  return <div style={{ overflowX: "auto" }}>{children}</div>;
}

const signed = (n: number) => (n > 0 ? `+${n}` : String(n));
