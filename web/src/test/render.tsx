import { render } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { vi } from "vitest";
import { AppRoutes, Providers } from "../App";
import { session } from "../auth/session";

type Handler = (req: { url: string; method: string; body: unknown; headers: Headers }) => { status?: number; body?: unknown } | unknown;

export type Call = { method: string; url: string; body: unknown; auth: string | null; key: string | null };

/**
 * Replaces fetch with a tiny fake API. Keys are "METHOD /path" (query string ignored) or "/path" for GET.
 * A handler returns the JSON body, or { status, body } for other statuses. Unknown routes are 404.
 */
export function mockApi(routes: Record<string, Handler | unknown>) {
  const calls: Call[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init: RequestInit = {}) => {
      const method = (init.method ?? "GET").toUpperCase();
      const path = url.split("?")[0];
      const headers = new Headers(init.headers);
      const body = typeof init.body === "string" ? JSON.parse(init.body) : undefined;
      calls.push({ method, url, body, auth: headers.get("Authorization"), key: headers.get("Idempotency-Key") });

      const route = routes[`${method} ${path}`] ?? (method === "GET" ? routes[path] : undefined);
      if (route === undefined) return new Response(JSON.stringify({ title: "Not found" }), { status: 404 });
      const out = typeof route === "function" ? (route as Handler)({ url, method, body, headers }) : route;
      const wrapped = out && typeof out === "object" && "status" in out ? (out as { status: number; body?: unknown }) : { status: 200, body: out };
      return new Response(wrapped.status === 204 ? null : JSON.stringify(wrapped.body ?? {}), { status: wrapped.status });
    }),
  );
  return calls;
}

/** Renders the whole app at a URL, with a fresh signed-out session. */
export function renderApp(path = "/") {
  session.set(null);
  return render(
    <MemoryRouter initialEntries={[path]}>
      <Providers>
        <AppRoutes />
      </Providers>
    </MemoryRouter>,
  );
}

export const customer = { id: "u1", email: "ana@example.com", displayName: "Ana", roles: ["Customer"] };
export const admin = { id: "a1", email: "admin@example.com", displayName: "Boss", roles: ["Admin", "Customer"] };
export const authFor = (user: typeof customer, token = "token-" + user.id) => ({ accessToken: token, expiresAt: "2030-01-01T00:00:00Z", user });
