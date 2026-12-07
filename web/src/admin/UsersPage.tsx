import { useEffect, useState } from "react";
import { Alert, Badge, EmptyState, Input, Pagination, Skeleton, Stack, Switch, Table, Text } from "@stylhero/ui";
import { Search } from "lucide-react";
import { useAuth } from "../auth/AuthProvider";
import { apiFetch, HttpError } from "../auth/session";
import type { Paged } from "../catalog/api";

export type AdminUser = { id: string; email: string; displayName: string; roles: string[]; createdAt: string; lockedOut: boolean };

const PAGE_SIZE = 20;

export function UsersPage() {
  const { user: me } = useAuth();
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState({ search: "", page: 1 });
  const [result, setResult] = useState<Paged<AdminUser> | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [version, setVersion] = useState(0); // bump to reload after a change

  useEffect(() => {
    const t = setTimeout(() => setQuery((q) => (q.search === search ? q : { search, page: 1 })), 300);
    return () => clearTimeout(t);
  }, [search]);

  useEffect(() => {
    const ctrl = new AbortController();
    const params = new URLSearchParams({ page: String(query.page), pageSize: String(PAGE_SIZE) });
    if (query.search.trim()) params.set("search", query.search.trim());
    apiFetch<Paged<AdminUser>>(`/api/admin/users?${params}`, { signal: ctrl.signal }).then(setResult, (e: unknown) => {
      if (!ctrl.signal.aborted) setError(e instanceof Error ? e.message : "Couldn't load users");
    });
    return () => ctrl.abort();
  }, [query, version]);

  const setAdmin = async (u: AdminUser, admin: boolean) => {
    setError(null);
    try {
      await apiFetch(`/api/admin/users/${encodeURIComponent(u.id)}/roles/admin`, { method: admin ? "PUT" : "DELETE" });
      setVersion((v) => v + 1);
    } catch (e) {
      setError(e instanceof HttpError ? e.message : "Couldn't change the role");
    }
  };

  return (
    <Stack gap={6}>
      <Text variant="h1">Users</Text>
      <Input label="Search" type="search" value={search} onChange={(e) => setSearch(e.target.value)} start={<Search size={16} aria-hidden />} placeholder="Name or email" />
      {error && <Alert tone="danger">{error}</Alert>}
      {!result ? (
        <Skeleton variant="rect" height={160} />
      ) : result.items.length === 0 ? (
        <EmptyState title="No users match" />
      ) : (
        <>
          <div style={{ overflowX: "auto" }}>
            <Table>
              <thead>
                <tr>
                  <th scope="col">Name</th>
                  <th scope="col">Email</th>
                  <th scope="col">Roles</th>
                  <th scope="col">Joined</th>
                  <th scope="col">Admin</th>
                </tr>
              </thead>
              <tbody>
                {result.items.map((u) => {
                  const admin = u.roles.includes("Admin");
                  return (
                    <tr key={u.id}>
                      <td>{u.displayName}</td>
                      <td>{u.email}</td>
                      <td>
                        <Stack direction="row" gap={1} wrap>
                          {u.roles.map((r) => (
                            <Badge key={r} tone={r === "Admin" ? "primary" : "neutral"}>
                              {r}
                            </Badge>
                          ))}
                          {u.lockedOut && <Badge tone="warning">Locked</Badge>}
                        </Stack>
                      </td>
                      <td>{new Date(u.createdAt).toLocaleDateString()}</td>
                      <td>
                        <Switch
                          label={<span className="sh-visually-hidden">Admin: {u.displayName}</span>}
                          checked={admin}
                          disabled={u.id === me?.id}
                          title={u.id === me?.id ? "You can't remove your own Admin role" : undefined}
                          onChange={(e) => setAdmin(u, e.target.checked)}
                        />
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </Table>
          </div>
          {result.totalPages > 1 && <Pagination page={result.page} count={result.totalPages} onPageChange={(page) => setQuery((q) => ({ ...q, page }))} />}
        </>
      )}
    </Stack>
  );
}
