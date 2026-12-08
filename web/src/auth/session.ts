// The signed-in session, kept in memory only. The access token never touches localStorage,
// so an XSS bug can't read a long-lived login; the refresh token is in an HttpOnly cookie JS can't see.

export type User = { id: string; email: string; displayName: string; roles: string[] };
/** cartNotes: what merging the guest cart into the account had to cap or drop (sign-in and sign-up only). */
export type AuthResponse = { accessToken: string; expiresAt: string; user: User; cartNotes?: string[] | null };

type Listener = (user: User | null) => void;

let accessToken: string | null = null;
let currentUser: User | null = null;
const listeners = new Set<Listener>();

export const session = {
  get user() {
    return currentUser;
  },
  get token() {
    return accessToken;
  },
  set(auth: AuthResponse | null) {
    accessToken = auth?.accessToken ?? null;
    currentUser = auth?.user ?? null;
    listeners.forEach((l) => l(currentUser));
  },
  subscribe(l: Listener) {
    listeners.add(l);
    return () => {
      listeners.delete(l);
    };
  },
};

let refreshing: Promise<boolean> | null = null;

/**
 * Asks for a new access token with the refresh cookie. Calls made while one is in flight share it:
 * two refreshes with the same cookie would look like a replayed token to the server.
 */
export function refreshSession(): Promise<boolean> {
  refreshing ??= fetch("/api/auth/refresh", { method: "POST", credentials: "same-origin" })
    .then(async (res) => {
      if (!res.ok) {
        session.set(null);
        return false;
      }
      session.set((await res.json()) as AuthResponse);
      return true;
    })
    .catch(() => false)
    .finally(() => {
      refreshing = null;
    });
  return refreshing;
}

export class HttpError extends Error {
  readonly status: number;
  readonly body: unknown;
  constructor(status: number, message: string, body?: unknown) {
    super(message);
    this.status = status;
    this.body = body;
  }
}

/** fetch for our API: adds the Bearer token, and on a 401 refreshes once and retries. Returns parsed JSON. */
export async function apiFetch<T>(path: string, init: RequestInit = {}, retry = true): Promise<T> {
  const headers = new Headers(init.headers);
  if (accessToken) headers.set("Authorization", `Bearer ${accessToken}`);
  if (init.body && !headers.has("Content-Type")) headers.set("Content-Type", "application/json");

  const res = await fetch(path, { ...init, headers, credentials: "same-origin" });
  if (res.status === 401 && retry && accessToken && (await refreshSession())) return apiFetch<T>(path, init, false);
  if (!res.ok) {
    const body = await res.json().catch(() => undefined);
    const title = (body as { title?: string } | undefined)?.title;
    throw new HttpError(res.status, title ?? `${res.status} ${res.statusText}`, body);
  }
  return (res.status === 204 ? undefined : await res.json()) as T;
}
