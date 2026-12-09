import { useState } from "react";
import { Alert, Button, Card, Dialog, Input, Skeleton, Stack, Table, Text, useToast } from "@stylhero/ui";
import { Pencil, Plus, Trash2 } from "lucide-react";
import { problemMessage, useApi } from "../inventory/api";
import { adminCatalogApi, fieldErrors, slugify, type AdminCategory } from "./catalogApi";

export function AdminCategoriesPage() {
  const toast = useToast();
  const { data, error, reload } = useApi<AdminCategory[]>("/api/admin/categories");
  const [name, setName] = useState("");
  const [busy, setBusy] = useState(false);
  const [addError, setAddError] = useState<string | null>(null);
  const [dialog, setDialog] = useState<{ kind: "rename" | "delete"; category: AdminCategory } | null>(null);

  const add = async () => {
    if (!name.trim()) return setAddError("Give the category a name.");
    setBusy(true);
    setAddError(null);
    try {
      const created = await adminCatalogApi.createCategory(name.trim(), "");
      toast({ message: `${created.name} is added.`, tone: "success" });
      setName("");
      reload();
    } catch (e) {
      setAddError(problemMessage(e, "Couldn't add the category."));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Stack gap={6}>
      <Text variant="h1">Categories</Text>
      <Card title="Add a category" titleAs="h2">
        <Stack direction="row" gap={3} align="end" wrap>
          <div style={{ flex: "1 1 260px" }}>
            <Input label="Name" value={name} onChange={(e) => (setName(e.target.value), setAddError(null))} maxLength={100} error={addError ?? undefined} hint={name.trim() ? `Slug: ${slugify(name)}` : undefined} />
          </div>
          <Button onClick={add} loading={busy}>
            <Plus size={16} aria-hidden /> Add
          </Button>
        </Stack>
      </Card>
      {error && <Alert tone="danger">{error}</Alert>}
      {!data && !error && <Skeleton variant="rect" height={160} />}
      {data && (
        <div style={{ overflowX: "auto" }}>
          <Table>
            <thead>
              <tr>
                <th scope="col">Name</th>
                <th scope="col">Slug</th>
                <th scope="col" style={{ textAlign: "end" }}>Products</th>
                <th scope="col">
                  <span className="sh-visually-hidden">Actions</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {data.map((c) => (
                <tr key={c.id}>
                  <td>{c.name}</td>
                  <td>{c.slug}</td>
                  <td style={{ textAlign: "end" }}>{c.productCount}</td>
                  <td style={{ textAlign: "end", whiteSpace: "nowrap" }}>
                    <Button size="sm" variant="ghost" onClick={() => setDialog({ kind: "rename", category: c })} aria-label={`Rename ${c.name}`}>
                      <Pencil size={14} aria-hidden />
                    </Button>
                    <Button
                      size="sm"
                      variant="ghost"
                      onClick={() => setDialog({ kind: "delete", category: c })}
                      disabled={c.productCount > 0}
                      title={c.productCount > 0 ? "Only an empty category can be deleted" : undefined}
                      aria-label={`Delete ${c.name}`}
                    >
                      <Trash2 size={14} aria-hidden />
                    </Button>
                  </td>
                </tr>
              ))}
            </tbody>
          </Table>
        </div>
      )}
      {dialog?.kind === "rename" && <RenameDialog category={dialog.category} onClose={() => setDialog(null)} onDone={reload} />}
      {dialog?.kind === "delete" && <DeleteDialog category={dialog.category} onClose={() => setDialog(null)} onDone={reload} />}
    </Stack>
  );
}

type DialogProps = { category: AdminCategory; onClose: () => void; onDone: () => void };

function RenameDialog({ category, onClose, onDone }: DialogProps) {
  const toast = useToast();
  const [name, setName] = useState(category.name);
  const [slug, setSlug] = useState(category.slug);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [errors, setErrors] = useState<Record<string, string>>({});

  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      const saved = await adminCatalogApi.updateCategory(category.id, name, slug);
      toast({ message: `${saved.name} is saved.`, tone: "success" });
      onClose();
      onDone();
    } catch (e) {
      setErrors(fieldErrors(e));
      setError(problemMessage(e, "Couldn't save the category."));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={`Rename ${category.name}`}
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Cancel</Button>
          <Button onClick={save} loading={busy}>Save</Button>
        </>
      }
    >
      <Stack gap={3}>
        {error && <Alert tone="danger">{error}</Alert>}
        <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} maxLength={100} error={errors.name} required />
        <Input label="Slug" value={slug} onChange={(e) => setSlug(e.target.value)} maxLength={100} error={errors.slug} hint="Changing it changes the shop's category links." />
      </Stack>
    </Dialog>
  );
}

function DeleteDialog({ category, onClose, onDone }: DialogProps) {
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const remove = async () => {
    setBusy(true);
    setError(null);
    try {
      await adminCatalogApi.deleteCategory(category.id);
      toast({ message: `${category.name} is deleted.`, tone: "success" });
      onClose();
      onDone();
    } catch (e) {
      setError(problemMessage(e, "Couldn't delete the category."));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      open
      onClose={onClose}
      title={`Delete ${category.name}?`}
      footer={
        <>
          <Button variant="ghost" onClick={onClose}>Keep it</Button>
          <Button variant="danger" onClick={remove} loading={busy}>
            <Trash2 size={14} aria-hidden /> Delete
          </Button>
        </>
      }
    >
      <Stack gap={3}>
        {error && <Alert tone="danger">{error}</Alert>}
        <Text>It has no products. This can't be undone.</Text>
      </Stack>
    </Dialog>
  );
}
