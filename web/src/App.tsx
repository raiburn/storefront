import { forwardRef, type AnchorHTMLAttributes } from "react";
import { BrowserRouter, Link as RouterLink, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from "react-router";
import { AppBar, Button, Container, CountBadge, IconButton, LinkProvider, Menu, SkipLink, Spinner, Stack, ToastProvider } from "@stylhero/ui";
import { ChevronDown, ClipboardList, FolderTree, LogOut, Package, Receipt, Shield, ShoppingCart, Tags } from "lucide-react";
import { AuthProvider, useAuth } from "./auth/AuthProvider";
import { RegisterPage, SignInPage } from "./auth/AuthPages";
import { AdminCategoriesPage } from "./admin/CategoriesPage";
import { AdminOrderPage, AdminOrdersPage } from "./admin/OrdersPage";
import { ProductEditorPage } from "./admin/ProductEditorPage";
import { AdminProductsPage } from "./admin/ProductsPage";
import { UsersPage } from "./admin/UsersPage";
import { InventoryPage } from "./inventory/InventoryPage";
import { CartPage } from "./cart/CartPage";
import { CartProvider, useCart } from "./cart/CartProvider";
import { CatalogPage } from "./catalog/CatalogPage";
import { ProductPage } from "./catalog/ProductPage";
import { CheckoutPage } from "./orders/CheckoutPage";
import { OrderPage, OrdersPage } from "./orders/OrderPages";

/** Lets every Stylhero link (Link, AppBar, Button with href) navigate with React Router instead of reloading the page. */
const AppLink = forwardRef<HTMLAnchorElement, AnchorHTMLAttributes<HTMLAnchorElement> & { href: string }>(({ href, ...props }, ref) =>
  /^https?:\/\//.test(href) ? <a ref={ref} href={href} {...props} /> : <RouterLink ref={ref} to={href} {...props} />,
);

function AccountActions() {
  const { user, isAdmin, logout, loading } = useAuth();
  const navigate = useNavigate();
  if (loading) return null;
  if (!user)
    return (
      <Button variant="secondary" size="sm" href="/signin">
        Sign in
      </Button>
    );
  return (
    <Menu
      placement="bottom-end"
      trigger={
        <Button variant="ghost" size="sm">
          {user.displayName} <ChevronDown size={14} aria-hidden />
        </Button>
      }
      items={[
        { label: "Orders", icon: <Receipt size={16} aria-hidden />, onSelect: () => navigate("/orders") },
        ...(isAdmin
          ? [
              { label: "Admin: products", icon: <Tags size={16} aria-hidden />, onSelect: () => navigate("/admin/products") },
              { label: "Admin: categories", icon: <FolderTree size={16} aria-hidden />, onSelect: () => navigate("/admin/categories") },
              { label: "Admin: orders", icon: <ClipboardList size={16} aria-hidden />, onSelect: () => navigate("/admin/orders") },
              { label: "Admin: inventory", icon: <Package size={16} aria-hidden />, onSelect: () => navigate("/admin/inventory") },
              { label: "Admin: users", icon: <Shield size={16} aria-hidden />, onSelect: () => navigate("/admin/users") },
            ]
          : []),
        { label: "Sign out", icon: <LogOut size={16} aria-hidden />, onSelect: () => void logout().then(() => navigate("/")) },
      ]}
    />
  );
}

function CartButton() {
  const { cart } = useCart();
  const count = cart?.itemCount ?? 0;
  // the button says "Cart"; the badge adds "3 items in cart" for screen readers (hidden at 0)
  return (
    <CountBadge count={count} label={`${count} ${count === 1 ? "item" : "items"} in cart`}>
      <IconButton href="/cart" label="Cart" variant="ghost">
        <ShoppingCart size={18} aria-hidden />
      </IconButton>
    </CountBadge>
  );
}

/** Routes inside need a signed-in user; signed-out users go to sign in and come back after (a guest cart merges on the way). */
function RequireSignedIn() {
  const { user, loading } = useAuth();
  const location = useLocation();
  if (loading) return <Spinner label="Checking your session" />;
  if (!user) return <Navigate to="/signin" replace state={{ from: location.pathname + location.search }} />;
  return <Outlet />;
}

/** Routes inside need the Admin role; signed-out users go to sign in and come back after. */
function RequireAdmin() {
  const { user, isAdmin, loading } = useAuth();
  const location = useLocation();
  if (loading) return <Spinner label="Checking your session" />;
  if (!user) return <Navigate to="/signin" replace state={{ from: location.pathname + location.search }} />;
  if (!isAdmin) return <Navigate to="/" replace />;
  return <Outlet />;
}

function Layout() {
  const { pathname } = useLocation();
  return (
    <>
      <SkipLink href="#main" />
      <AppBar logo="Storefront" links={[{ label: "Shop", href: "/", active: pathname === "/" || pathname.startsWith("/products") }]} actions={
          <Stack direction="row" gap={2} align="center">
            <CartButton />
            <AccountActions />
          </Stack>
        } />
      <Container as="main" id="main" style={{ paddingBlock: 32 }}>
        <Outlet />
      </Container>
    </>
  );
}

export function AppRoutes() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<CatalogPage />} />
        <Route path="products/:slug" element={<ProductPage />} />
        <Route path="signin" element={<SignInPage />} />
        <Route path="register" element={<RegisterPage />} />
        <Route path="cart" element={<CartPage />} />
        <Route element={<RequireSignedIn />}>
          <Route path="checkout" element={<CheckoutPage />} />
          <Route path="orders" element={<OrdersPage />} />
          <Route path="orders/:number" element={<OrderPage />} />
        </Route>
        <Route element={<RequireAdmin />}>
          <Route path="admin/products" element={<AdminProductsPage />} />
          <Route path="admin/products/new" element={<ProductEditorPage />} />
          <Route path="admin/products/:id" element={<ProductEditorPage />} />
          <Route path="admin/categories" element={<AdminCategoriesPage />} />
          <Route path="admin/orders" element={<AdminOrdersPage />} />
          <Route path="admin/orders/:number" element={<AdminOrderPage />} />
          <Route path="admin/users" element={<UsersPage />} />
          <Route path="admin/inventory" element={<InventoryPage />} />
        </Route>
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>
  );
}

export function Providers({ children }: { children: React.ReactNode }) {
  return (
    <LinkProvider component={AppLink}>
      <ToastProvider>
        <AuthProvider>
          <CartProvider>{children}</CartProvider>
        </AuthProvider>
      </ToastProvider>
    </LinkProvider>
  );
}

export default function App() {
  return (
    <BrowserRouter>
      <Providers>
        <AppRoutes />
      </Providers>
    </BrowserRouter>
  );
}
