import { useEffect, useMemo, useRef, useState } from "react";
import { loadStripe, type Appearance, type Stripe, type StripeElementsOptions } from "@stripe/stripe-js";
import { Elements, PaymentElement, useElements, useStripe } from "@stripe/react-stripe-js";
import { Alert, Button, ChoiceCard, Dialog, FieldSet, Skeleton, Stack, Text } from "@stylhero/ui";
import { formatPrice } from "../catalog/api";
import type { PaymentConfig } from "./api";

export type Collected = { paymentMethodId: string } | { error: string };
export type Authenticated = { ok: true } | { error: string };

/**
 * What checkout needs from whichever payment form is showing: turn what the shopper entered into a payment
 * method, and, if the bank asks, show its 3-D Secure check. Stripe and the test form both provide one.
 */
export interface PaymentDriver {
  collect(): Promise<Collected>;
  authenticate(clientSecret: string): Promise<Authenticated>;
}

type Props = {
  config: PaymentConfig;
  /** What the server will charge, for the bank's check and Stripe's form. The server decides the real amount. */
  amount: number;
  currency: string;
  /** Called with the driver when the form is ready, and with null when it goes away. Pass a stable function. */
  onReady: (driver: PaymentDriver | null) => void;
};

/** The Payment card's content: Stripe's own card field, or test outcomes when the API runs without Stripe keys. */
export function PaymentFields(props: Props) {
  return props.config.provider === "stripe" && props.config.publishableKey ? (
    <StripeFields {...props} publishableKey={props.config.publishableKey} />
  ) : (
    <TestOutcomes {...props} />
  );
}

// ---------------- Stripe ----------------

// loadStripe adds Stripe's script to the page: once per key, however often checkout is opened
const stripes = new Map<string, Promise<Stripe | null>>();
const stripeFor = (key: string) => {
  if (!stripes.has(key)) stripes.set(key, loadStripe(key));
  return stripes.get(key)!;
};

/** Stripe draws its field in an iframe, which can't see our CSS: hand it the Stylhero tokens' values. */
function appearance(): Appearance {
  const css = getComputedStyle(document.documentElement);
  const token = (name: string, fallback: string) => css.getPropertyValue(name).trim() || fallback;
  return {
    theme: "stripe",
    variables: {
      colorPrimary: token("--primary", "#173a7a"),
      colorText: token("--ink", "#0b1b33"),
      colorTextSecondary: token("--ink-muted", "#4b5b73"),
      colorDanger: token("--danger", "#b3261e"),
      fontFamily: '"Plus Jakarta Sans", "Segoe UI", system-ui, sans-serif',
      borderRadius: token("--radius-md", "10px"),
    },
  };
}

function StripeFields({ publishableKey, config, amount, currency, onReady }: Props & { publishableKey: string }) {
  const stripe = stripeFor(publishableKey);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    stripe.then((s) => live && !s && setFailed(true)).catch(() => live && setFailed(true));
    return () => {
      live = false;
    };
  }, [stripe]);

  // "manual" creation: Stripe.js only makes a payment method; our API charges it inside the order's transaction
  const options = useMemo<StripeElementsOptions>(
    () => ({
      mode: "payment",
      amount: Math.round(amount * 100),
      currency: currency.toLowerCase(),
      paymentMethodCreation: "manual",
      allowedPaymentMethodTypes: ["card"], // Stripe.js "endive" rejects paymentMethodTypes and the Elements provider swallows the error
      appearance: appearance(),
      fonts: [{ cssSrc: "https://fonts.googleapis.com/css2?family=Plus+Jakarta+Sans:wght@400;600&display=swap" }],
    }),
    [amount, currency],
  );

  if (failed) return <Alert tone="danger">The card form couldn't load. Check your connection, or turn off a blocker for this page, and reload.</Alert>;
  return (
    <Elements stripe={stripe} options={options}>
      <StripeForm testMode={config.testMode} onReady={onReady} />
    </Elements>
  );
}

function StripeForm({ testMode, onReady }: { testMode: boolean; onReady: Props["onReady"] }) {
  const stripe = useStripe();
  const elements = useElements();
  const [shown, setShown] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);

  useEffect(() => {
    if (!stripe || !elements) return;
    onReady({
      async collect() {
        const { error: invalid } = await elements.submit(); // checks the fields and shows Stripe's own messages
        if (invalid) return { error: invalid.message ?? "Check your card details." };
        const { error, paymentMethod } = await stripe.createPaymentMethod({ elements });
        return error ? { error: error.message ?? "Check your card details." } : { paymentMethodId: paymentMethod.id };
      },
      async authenticate(clientSecret) {
        const { error } = await stripe.handleNextAction({ clientSecret }); // Stripe shows the bank's page over ours
        return error ? { error: error.message ?? "Your bank didn't confirm the payment. Nothing was charged." } : { ok: true };
      },
    });
    return () => onReady(null);
  }, [stripe, elements, onReady]);

  return (
    <Stack gap={3}>
      {testMode && (
        <Alert tone="info">
          Test mode. Card 4242 4242 4242 4242 is approved, 4000 0027 6000 3184 asks your bank to confirm (3-D Secure), and 4000 0000 0000 0002 is declined. Use any
          future date and any CVC.
        </Alert>
      )}
      {loadError && <Alert tone="danger">The card form couldn&apos;t load: {loadError}</Alert>}
      {!shown && !loadError && <Skeleton variant="rect" height={120} />}
      <PaymentElement
        onReady={() => setShown(true)}
        onLoadError={({ error }) => {
          console.error("Stripe Payment Element failed to load", error);
          setLoadError(error.message ?? "unknown error");
        }}
      />
    </Stack>
  );
}

// ---------------- test outcomes (no Stripe keys) ----------------

/** Stripe's own test payment methods: the API's fake gateway answers to the same ids. */
const testOutcomes = [
  { id: "pm_card_visa", label: "Approved", description: "The payment goes through." },
  { id: "pm_card_authenticationRequired", label: "Bank asks to confirm", description: "3-D Secure: you approve or fail it in the next step." },
  { id: "pm_card_chargeDeclined", label: "Declined", description: "The bank says no." },
  { id: "pm_card_chargeDeclinedInsufficientFunds", label: "Insufficient funds", description: "Declined for lack of money." },
] as const;

function TestOutcomes({ amount, onReady }: Props) {
  const [choice, setChoice] = useState<string>(testOutcomes[0].id);
  const chosen = useRef(choice);
  useEffect(() => {
    chosen.current = choice;
  }, [choice]);
  // the open bank check: the function that settles authenticate()'s promise
  const [check, setCheck] = useState<((answer: Authenticated) => void) | null>(null);

  useEffect(() => {
    onReady({
      collect: async () => ({ paymentMethodId: chosen.current }),
      // a Promise that the dialog's buttons settle (setCheck needs () => resolve: a bare function would be called as an updater)
      authenticate: () => new Promise<Authenticated>((resolve) => setCheck(() => resolve)),
    });
    return () => onReady(null);
  }, [onReady]);

  const answer = (a: Authenticated) => {
    check?.(a);
    setCheck(null);
  };

  return (
    <Stack gap={3}>
      <Alert tone="info">This test store runs without Stripe keys, so no card is needed: choose what the payment does.</Alert>
      <FieldSet legend="Test outcome">
        {testOutcomes.map((o) => (
          <ChoiceCard key={o.id} name="test-outcome" value={o.id} checked={choice === o.id} onChange={() => setChoice(o.id)} label={o.label} description={o.description} />
        ))}
      </FieldSet>
      <Dialog
        open={check !== null}
        onClose={() => answer({ error: "You closed your bank's check. Nothing was charged." })}
        title="Confirm with your bank (test)"
        footer={
          <>
            <Button variant="ghost" onClick={() => answer({ error: "Your bank couldn't confirm the payment. Nothing was charged." })}>
              Fail
            </Button>
            <Button onClick={() => answer({ ok: true })}>Approve</Button>
          </>
        }
      >
        <Text>Your bank asks you to approve a payment of {formatPrice(amount)} to Storefront. With a real card, this is your bank&apos;s own screen.</Text>
      </Dialog>
    </Stack>
  );
}
