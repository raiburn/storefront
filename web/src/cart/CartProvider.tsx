import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from "react";
import { useAuth } from "../auth/AuthProvider";
import { cartApi, emptyCart, type Cart } from "./api";

type CartState = {
  /** Null until the first load answers. */
  cart: Cart | null;
  /** Runs a cart call and keeps the cart it returns. Errors are thrown to the caller, which shows them. */
  update: (call: () => Promise<Cart>) => Promise<Cart>;
  reload: () => void;
};

const CartContext = createContext<CartState | null>(null);

/** Loads the cart once the session is known, and again whenever the user signs in or out (the cart changes owner). */
export function CartProvider({ children }: { children: ReactNode }) {
  const { user, loading } = useAuth();
  const [cart, setCart] = useState<Cart | null>(null);
  const [version, setVersion] = useState(0);
  const userId = user?.id ?? null;

  useEffect(() => {
    if (loading) return; // wait: loading the guest cart and then the customer's would flash the wrong one
    const ctrl = new AbortController();
    cartApi.get(ctrl.signal).then(setCart, () => {
      if (!ctrl.signal.aborted) setCart(emptyCart); // the badge isn't worth an error banner; the cart page shows errors
    });
    return () => ctrl.abort();
  }, [userId, loading, version]);

  const update = useCallback(async (call: () => Promise<Cart>) => {
    const next = await call();
    setCart(next);
    return next;
  }, []);

  const reload = useCallback(() => setVersion((v) => v + 1), []);

  return <CartContext.Provider value={{ cart, update, reload }}>{children}</CartContext.Provider>;
}

// eslint-disable-next-line react-refresh/only-export-components
export function useCart(): CartState {
  const ctx = useContext(CartContext);
  if (!ctx) throw new Error("useCart needs <CartProvider>");
  return ctx;
}
