import {
  browserTimeZone, createFormatter, datePattern, resolveWeekStart, timePattern, useI18n, ZonedDateTimePicker,
} from '@keel/react'
import { Badge, Code, Group, SegmentedControl, Stack, Table, Text, Title } from '@mantine/core'
import { useState } from 'react'
import { SortOrderDemo } from './SortOrderDemo'

/** The same record in every column: an instant, a calendar date and an amount (what a grid row of an order would hold). */
const RECORD = { at: '2026-03-15T13:30:00Z', due: '2026-03-31', amount: 1234567.89 }
const LOCALES = ['de-DE', 'en-GB', 'tr-TR', 'en-US'] as const
const ZONES = ['America/Chicago', 'Asia/Tokyo', 'Europe/Berlin', 'Pacific/Kiritimati'] as const
const WEEKDAY = ['Sunday', 'Monday', '', '', '', '', 'Saturday']

/**
 * Demo page `/formats` (feature ui.formats): one record formatted per formatting locale (independent of the UI language) and in a
 * viewer zone that differs from the browser's, plus a zoned date-time picker that explains DST gaps and overlaps.
 */
export function FormatsDemo() {
  const i18n = useI18n()
  const device = browserTimeZone()
  const [zone, setZone] = useState<string>(ZONES.find((z) => z !== device) ?? ZONES[0])
  const [picked, setPicked] = useState<{ instant: number | null; kind: string }>({ instant: Date.parse('2026-03-08T07:30:00Z'), kind: 'ok' })
  return (
    <Stack gap="md" p="xs" data-demo-page="formats">
      <Title order={4}>Formats and time zones</Title>
      <Group gap="xs">
        <Badge variant="light" tt="none" data-testid="demo-formats-ui">UI language: {i18n.locale}</Badge>
        <Badge variant="light" tt="none" data-testid="demo-formats-locale">Your formats: {i18n.formatLocale}</Badge>
        <Badge variant="light" tt="none" data-testid="demo-formats-device">Browser zone: {device}</Badge>
        <Badge variant="light" tt="none" data-testid="demo-formats-viewer">Your zone: {i18n.timeZone ?? device}</Badge>
      </Group>
      <Stack gap={4}>
        <Text fz="sm" fw={600}>Viewer zone for the table and the picker (not the browser's)</Text>
        <SegmentedControl size="xs" value={zone} onChange={setZone} data={[...ZONES]} data-testid="demo-formats-zone" />
      </Stack>
      <Table withTableBorder striped data-testid="demo-formats-table">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Formatting locale</Table.Th>
            <Table.Th>Date-time ({zone})</Table.Th>
            <Table.Th>Date</Table.Th>
            <Table.Th>Amount</Table.Th>
            <Table.Th>Input pattern</Table.Th>
            <Table.Th>Week starts</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {LOCALES.map((locale) => {
            const f = createFormatter({ locale, timeZone: zone })
            return (
              <Table.Tr key={locale} data-testid={`demo-formats-row-${locale}`}>
                <Table.Td><Code>{locale}</Code></Table.Td>
                <Table.Td data-testid={`demo-formats-at-${locale}`}>{f.dateTime(RECORD.at)}</Table.Td>
                <Table.Td>{f.date(RECORD.due)}</Table.Td>
                <Table.Td data-testid={`demo-formats-amount-${locale}`}>{f.number(RECORD.amount, 'decimal', 2)}</Table.Td>
                <Table.Td><Code>{`${datePattern(locale)} ${timePattern(locale)}`}</Code></Table.Td>
                <Table.Td data-testid={`demo-formats-week-${locale}`}>{WEEKDAY[resolveWeekStart(locale)]}</Table.Td>
              </Table.Tr>
            )
          })}
        </Table.Tbody>
      </Table>
      <Stack gap={4} maw={360}>
        <ZonedDateTimePicker
          label={`Pick a time in ${zone}`}
          description="Try 2026-03-08 02:30 in America/Chicago (a DST gap) or 2026-10-25 02:30 in Europe/Berlin (an overlap)."
          zone={zone}
          instant={picked.instant}
          onInstant={(instant, kind) => setPicked({ instant, kind })}
          data-testid="demo-formats-picker"
        />
        <Text fz="xs" c="dimmed" data-testid="demo-formats-instant">
          Stored instant: {picked.instant === null ? '—' : new Date(picked.instant).toISOString()} ({picked.kind})
        </Text>
      </Stack>
      <SortOrderDemo />
    </Stack>
  )
}
