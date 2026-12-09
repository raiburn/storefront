import { Stack, Text } from "@stylhero/ui";

/** "Subtotal ........ $52.50". The label on the amount lets tests and screen readers find it by name. */
export function SummaryRow({ label, value, strong }: { label: string; value: string; strong?: boolean }) {
  return (
    <Stack direction="row" justify="space-between" gap={3}>
      <Text variant={strong ? "h3" : "body"} as="p" style={{ flexShrink: 0 }}>{label}</Text>
      {/* a long value (an email, a payment id) wraps on its own side, still right-aligned */}
      <Text variant={strong ? "h3" : "body"} as="p" aria-label={`${label} ${value}`} style={{ textAlign: "end", overflowWrap: "anywhere", minWidth: 0 }}>
        {value}
      </Text>
    </Stack>
  );
}
