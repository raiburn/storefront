import { forwardRef, type AnchorHTMLAttributes } from "react";
import { BrowserRouter, Link as RouterLink, Navigate, Outlet, Route, Routes, useLocation, useNavigate } from "react-router";
import { AppBar, Button, Container, LinkProvider, Menu, SkipLink, Spinner, ToastProvider } from "@stylhero/ui";
import { ChevronDown, LogOut, Package, Shield } from "lucide-react";
import { AuthProvider, useAuth } from "./auth/AuthProvider";
import { RegisterPage, SignInPage } from "./auth/AuthPages";
import { UsersPage } from "./admin/UsersPage";
import { InventoryPage } from "./inventory/InventoryPage";
import { CatalogPage } from "./catalog/CatalogPage";
import { ProductPage } from "./catalog/ProductPage";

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
        ...(isAdmin
          ? [
              { label: "Admin: inventory", icon: <Package size={16} aria-hidden />, onSelect: () => navigate("/admin/inventory") },
              { label: "Admin: users", icon: <Shield size={16} aria-hidden />, onSelect: () => navigate("/admin/users") },
            ]
          : []),
        { label: "Sign out", icon: <LogOut size={16} aria-hidden />, onSelect: () => void logout().then(() => navigate("/")) },
      ]}
    />
  );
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
      <AppBar logo="Storefront" links={[{ label: "Shop", href: "/", active: pathname === "/" || pathname.startsWith("/products") }]} actions={<AccountActions />} />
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
        <Route element={<RequireAdmin />}>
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
        <AuthProvider>{children}</AuthProvider>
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
