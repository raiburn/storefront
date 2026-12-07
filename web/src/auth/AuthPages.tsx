import { useState, type FormEvent } from "react";
import { Navigate, useLocation, useNavigate } from "react-router";
import { Alert, Button, Card, IconButton, Input, Link, Stack, Text } from "@stylhero/ui";
import { Eye, EyeOff } from "lucide-react";
import { useAuth } from "./AuthProvider";
import { HttpError } from "./session";

function PasswordInput({ label, value, onChange, autoComplete, hint }: { label: string; value: string; onChange: (v: string) => void; autoComplete: string; hint?: string }) {
  const [shown, setShown] = useState(false);
  return (
    <Input
      label={label}
      type={shown ? "text" : "password"}
      value={value}
      onChange={(e) => onChange(e.target.value)}
      autoComplete={autoComplete}
      hint={hint}
      required
      end={
        <IconButton type="button" size="sm" label={shown ? "Hide password" : "Show password"} onClick={() => setShown((s) => !s)}>
          {shown ? <EyeOff size={16} aria-hidden /> : <Eye size={16} aria-hidden />}
        </IconButton>
      }
    />
  );
}

/** Where to go after signing in: back to the page that sent the user here, or home. */
function useReturnTo() {
  const location = useLocation();
  return (location.state as { from?: string } | null)?.from ?? "/";
}

function errorMessage(e: unknown) {
  if (e instanceof HttpError) {
    const errors = (e.body as { errors?: Record<string, string[]> } | undefined)?.errors;
    const first = errors && Object.values(errors).flat()[0];
    return first ?? e.message;
  }
  return "Something went wrong. Try again.";
}

export function SignInPage() {
  const { login, user } = useAuth();
  const navigate = useNavigate();
  const returnTo = useReturnTo();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  if (user) return <Navigate to={returnTo} replace />;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await login(email, password);
      navigate(returnTo, { replace: true });
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Stack align="center" gap={4}>
      <Text variant="h1">Sign in</Text>
      <Card style={{ width: "100%", maxWidth: 420 }}>
        <form onSubmit={submit}>
          <Stack gap={4}>
            {error && <Alert tone="danger">{error}</Alert>}
            <Input label="Email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} autoComplete="email" required />
            <PasswordInput label="Password" value={password} onChange={setPassword} autoComplete="current-password" />
            <Button type="submit" loading={busy} fullWidth>
              Sign in
            </Button>
            <Text tone="muted">
              New here? <Link href="/register">Create an account</Link>
            </Text>
          </Stack>
        </form>
      </Card>
    </Stack>
  );
}

export function RegisterPage() {
  const { register, user } = useAuth();
  const navigate = useNavigate();
  const [name, setName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  if (user) return <Navigate to="/" replace />;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await register(email, password, name);
      navigate("/", { replace: true });
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Stack align="center" gap={4}>
      <Text variant="h1">Create an account</Text>
      <Card style={{ width: "100%", maxWidth: 420 }}>
        <form onSubmit={submit}>
          <Stack gap={4}>
            {error && <Alert tone="danger">{error}</Alert>}
            <Input label="Name" value={name} onChange={(e) => setName(e.target.value)} autoComplete="name" required maxLength={100} />
            <Input label="Email" type="email" value={email} onChange={(e) => setEmail(e.target.value)} autoComplete="email" required />
            <PasswordInput label="Password" value={password} onChange={setPassword} autoComplete="new-password" hint="At least 8 characters." />
            <Button type="submit" loading={busy} fullWidth>
              Create account
            </Button>
            <Text tone="muted">
              Already have one? <Link href="/signin">Sign in</Link>
            </Text>
          </Stack>
        </form>
      </Card>
    </Stack>
  );
}
