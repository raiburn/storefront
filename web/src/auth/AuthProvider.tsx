import { createContext, useContext, useEffect, useState, useSyncExternalStore, type ReactNode } from "react";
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
      session.set(await apiFetch<AuthResponse>("/api/auth/login", { method: "POST", body: JSON.stringify({ email, password }) }));
    },
    register: async (email, password, displayName) => {
      session.set(await apiFetch<AuthResponse>("/api/auth/register", { method: "POST", body: JSON.stringify({ email, password, displayName }) }));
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
