import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { admin, authFor, customer, mockApi, renderApp } from "../test/render";
import { refreshSession, session } from "./session";

const emptyCatalog = { "/api/categories": [], "/api/products": { items: [], page: 1, pageSize: 12, totalCount: 0, totalPages: 0 } };
const signedOut = { "POST /api/auth/refresh": { status: 401 } };

afterEach(() => vi.unstubAllGlobals());

describe("session", () => {
  it("restores the session from the refresh cookie on load", async () => {
    mockApi({ ...emptyCatalog, "POST /api/auth/refresh": authFor(customer) });
    renderApp("/");
    expect(await screen.findByRole("button", { name: /Ana/ })).toBeInTheDocument();
  });

  it("shows Sign in when there's no session", async () => {
    mockApi({ ...emptyCatalog, ...signedOut });
    renderApp("/");
    expect(await screen.findByRole("link", { name: "Sign in" })).toHaveAttribute("href", "/signin");
  });

  it("shares one refresh request between callers (two at once would look like a replay)", async () => {
    const calls = mockApi({ "POST /api/auth/refresh": authFor(customer) });
    await Promise.all([refreshSession(), refreshSession(), refreshSession()]);
    expect(calls.filter((c) => c.url === "/api/auth/refresh")).toHaveLength(1);
    expect(session.token).toBe("token-u1");
  });

  it("keeps the access token out of localStorage", async () => {
    mockApi({ ...emptyCatalog, "POST /api/auth/refresh": authFor(customer) });
    renderApp("/");
    await screen.findByRole("button", { name: /Ana/ });
    expect(JSON.stringify({ ...localStorage })).not.toContain("token-u1");
  });
});

describe("sign in", () => {
  it("signs in and goes home", async () => {
    const calls = mockApi({ ...emptyCatalog, ...signedOut, "POST /api/auth/login": authFor(customer) });
    const user = userEvent.setup();
    renderApp("/signin");

    await user.type(await screen.findByLabelText("Email"), "ana@example.com");
    await user.type(screen.getByLabelText("Password"), "correct-horse");
    await user.click(screen.getByRole("button", { name: "Sign in" }));

    expect(await screen.findByRole("heading", { name: "Shop" })).toBeInTheDocument();
    expect(calls.find((c) => c.url === "/api/auth/login")?.body).toEqual({ email: "ana@example.com", password: "correct-horse" });
  });

  it("shows the API's message on a wrong password", async () => {
    mockApi({ ...signedOut, "POST /api/auth/login": { status: 401, body: { title: "Wrong email or password, or too many attempts. Try again in a few minutes." } } });
    const user = userEvent.setup();
    renderApp("/signin");

    await user.type(await screen.findByLabelText("Email"), "ana@example.com");
    await user.type(screen.getByLabelText("Password"), "nope-nope");
    await user.click(screen.getByRole("button", { name: "Sign in" }));
    expect(await screen.findByText(/Wrong email or password/)).toBeInTheDocument();
  });

  it("shows the rate limit's message after too many attempts", async () => {
    mockApi({ ...signedOut, "POST /api/auth/login": { status: 429, body: { status: 429, title: "Too many attempts. Try again in 37 seconds." } } });
    const user = userEvent.setup();
    renderApp("/signin");

    await user.type(await screen.findByLabelText("Email"), "ana@example.com");
    await user.type(screen.getByLabelText("Password"), "nope-nope");
    await user.click(screen.getByRole("button", { name: "Sign in" }));
    expect(await screen.findByText("Too many attempts. Try again in 37 seconds.")).toBeInTheDocument();
  });

  it("can show the password", async () => {
    mockApi(signedOut);
    const user = userEvent.setup();
    renderApp("/signin");
    const password = await screen.findByLabelText("Password");
    expect(password).toHaveAttribute("type", "password");
    await user.click(screen.getByRole("button", { name: "Show password" }));
    expect(password).toHaveAttribute("type", "text");
  });
});

describe("create account", () => {
  it("registers and is signed in", async () => {
    const calls = mockApi({ ...emptyCatalog, ...signedOut, "POST /api/auth/register": { status: 201, body: authFor(customer) } });
    const user = userEvent.setup();
    renderApp("/register");

    await user.type(await screen.findByLabelText("Name"), "Ana");
    await user.type(screen.getByLabelText("Email"), "ana@example.com");
    await user.type(screen.getByLabelText("Password"), "correct-horse");
    await user.click(screen.getByRole("button", { name: "Create account" }));

    expect(await screen.findByRole("button", { name: /Ana/ })).toBeInTheDocument();
    expect(calls.find((c) => c.url === "/api/auth/register")?.body).toEqual({ email: "ana@example.com", password: "correct-horse", displayName: "Ana" });
  });

  it("shows validation errors from the API", async () => {
    mockApi({ ...signedOut, "POST /api/auth/register": { status: 409, body: { title: "An account with this email already exists." } } });
    const user = userEvent.setup();
    renderApp("/register");
    await user.type(await screen.findByLabelText("Name"), "Ana");
    await user.type(screen.getByLabelText("Email"), "ana@example.com");
    await user.type(screen.getByLabelText("Password"), "correct-horse");
    await user.click(screen.getByRole("button", { name: "Create account" }));
    expect(await screen.findByText("An account with this email already exists.")).toBeInTheDocument();
  });
});

describe("admin", () => {
  const users = {
    items: [
      { id: "a1", email: "admin@example.com", displayName: "Boss", roles: ["Admin", "Customer"], createdAt: "2026-12-01T00:00:00Z", lockedOut: false },
      { id: "u1", email: "ana@example.com", displayName: "Ana", roles: ["Customer"], createdAt: "2026-12-02T00:00:00Z", lockedOut: true },
    ],
    page: 1, pageSize: 20, totalCount: 2, totalPages: 1,
  };

  it("sends signed-out visitors to sign in", async () => {
    mockApi(signedOut);
    renderApp("/admin/users");
    expect(await screen.findByRole("heading", { name: "Sign in" })).toBeInTheDocument();
  });

  it("sends customers home", async () => {
    mockApi({ ...emptyCatalog, "POST /api/auth/refresh": authFor(customer) });
    renderApp("/admin/users");
    expect(await screen.findByRole("heading", { name: "Shop" })).toBeInTheDocument();
  });

  it("lists users and grants Admin with the bearer token", async () => {
    const calls = mockApi({ "POST /api/auth/refresh": authFor(admin), "/api/admin/users": users, "PUT /api/admin/users/u1/roles/admin": { status: 204 } });
    const user = userEvent.setup();
    renderApp("/admin/users");

    const rows = await screen.findAllByRole("row");
    expect(rows).toHaveLength(3);
    expect(within(rows[2]).getByText("Locked")).toBeInTheDocument();
    // you can't remove your own admin role
    expect(screen.getByRole("switch", { name: "Admin: Boss" })).toBeDisabled();

    await user.click(screen.getByRole("switch", { name: "Admin: Ana" }));
    await waitFor(() => expect(calls.some((c) => c.method === "PUT" && c.url === "/api/admin/users/u1/roles/admin")).toBe(true));
    expect(calls.find((c) => c.method === "PUT")?.auth).toBe("Bearer token-a1");
  });

  it("refreshes an expired token once and retries", async () => {
    let refreshes = 0;
    let listCalls = 0;
    mockApi({
      "POST /api/auth/refresh": () => authFor(admin, `token-${++refreshes}`),
      "/api/admin/users": ({ headers }: { headers: Headers }) => {
        listCalls++;
        return headers.get("Authorization") === "Bearer token-1" ? { status: 401 } : users;
      },
    });
    renderApp("/admin/users");
    expect(await screen.findByText("ana@example.com")).toBeInTheDocument();
    expect(refreshes).toBe(2);
    expect(listCalls).toBe(2);
  });
});
