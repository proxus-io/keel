import { compareCodePoints, useI18n } from '@keel/react'
import { Code, Group, Stack, Table, Text } from '@mantine/core'

/** Names whose order differs by language: Turkish letters, German umlauts and ß, accents, case. */
const NAMES = ['Zeytin', 'Çay', 'cay', 'Dere', 'Ördek', 'Ozan', 'Şeker', 'Sabun', 'İnci', 'Irmak', 'ılık', 'ilik', 'Äpfel', 'Apfel', 'Straße', 'Émile', 'eagle']

const COLUMNS = [
  { key: 'codepoint', label: 'Code point (ui.sortOrder = codepoint)', sort: (a: string, b: string) => compareCodePoints(a, b) },
  { key: 'tr', label: 'Turkish (tr-x-icu)', sort: new Intl.Collator('tr').compare },
  { key: 'de', label: 'German (de-x-icu)', sort: new Intl.Collator('de').compare },
] as const

/**
 * Feature ui.formats: the text sort order of lists, lookups, groups and exports. The server sorts with the PostgreSQL ICU collation of
 * the caller's formatting locale (`ui.sortOrder = locale`, the default) or in code point order; this table shows the same orders with
 * the browser's collator next to each other.
 */
export function SortOrderDemo() {
  const i18n = useI18n()
  const sorted = COLUMNS.map((c) => [...NAMES].sort(c.sort))
  return (
    <Stack gap={4} data-testid="demo-sort-order">
      <Group gap="xs">
        <Text fz="sm" fw={600}>Text sort order</Text>
        <Text fz="xs" c="dimmed">
          Lists sort in your formats' language (<Code>{i18n.formatLocale}</Code>); equality, filters and uniqueness stay exact.
        </Text>
      </Group>
      <Table withTableBorder striped data-testid="demo-sort-table">
        <Table.Thead>
          <Table.Tr>
            {COLUMNS.map((c) => (
              <Table.Th key={c.key}>{c.label}</Table.Th>
            ))}
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {NAMES.map((_, row) => (
            <Table.Tr key={row}>
              {COLUMNS.map((c, col) => (
                <Table.Td key={c.key} data-testid={`demo-sort-${c.key}-${row}`}>{sorted[col]![row]}</Table.Td>
              ))}
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Stack>
  )
}
