import { Stack, Text } from "@stylhero/ui";

/** "Subtotal ........ $52.50". The label on the amount lets tests and screen readers find it by name. */
export function SummaryRow({ label, value, strong }: { label: string; value: string; strong?: boolean }) {
  return (
    <Stack direction="row" justify="space-between" gap={3}>
      <Text variant={strong ? "h3" : "body"} as="p">{label}</Text>
      <Text variant={strong ? "h3" : "body"} as="p" aria-label={`${label} ${value}`}>{value}</Text>
    </Stack>
  );
}
