import { createContext, useContext, useEffect, useState, useSyncExternalStore, type ReactNode } from "react";
import { useToast } from "@stylhero/ui";
import { apiFetch, refreshSession, session, type AuthResponse, type User } from "./session";

type AuthState = {
  user: User | null;
  /** True until the first refresh attempt on page load has answered. */
  loading: boolean;
  isAdmin: boolean;
  login: (email: string, password: string) => Promise<void>;
  register: (email: string, password: string, displayName: string) => Promise<void>;
  logout: () => Promise<void>;
};

const AuthContext = createContext<AuthState | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const user = useSyncExternalStore(session.subscribe, () => session.user);
  const [loading, setLoading] = useState(true);
  const toast = useToast();

  // signing in moves the guest cart into the account; say if a line had to be capped or dropped
  const signedIn = (auth: AuthResponse) => {
    session.set(auth);
    for (const note of auth.cartNotes ?? []) toast({ message: note, tone: "info", duration: 0 });
  };

  // on page load the access token is gone (memory only); the refresh cookie gets a new one if the user was signed in
  useEffect(() => {
    let live = true;
    refreshSession().finally(() => live && setLoading(false));
    return () => {
      live = false;
    };
  }, []);

  const value: AuthState = {
    user,
    loading,
    isAdmin: !!user?.roles.includes("Admin"),
    login: async (email, password) => {
      signedIn(await apiFetch<AuthResponse>("/api/auth/login", { method: "POST", body: JSON.stringify({ email, password }) }));
    },
    register: async (email, password, displayName) => {
      signedIn(await apiFetch<AuthResponse>("/api/auth/register", { method: "POST", body: JSON.stringify({ email, password, displayName }) }));
    },
    logout: async () => {
      await apiFetch("/api/auth/logout", { method: "POST" }).catch(() => {});
      session.set(null);
    },
  };

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

// eslint-disable-next-line react-refresh/only-export-components
export function useAuth(): AuthState {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error("useAuth needs <AuthProvider>");
  return ctx;
}
