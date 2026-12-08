// Debug view of one transformation: the frames going in and coming out (first rows of each, compact tables) and the step's issue.

import { Alert, Badge, Group, ScrollArea, Stack, Table, Text } from '@mantine/core'
import { currentFormatLocale, t } from '../../../../i18n/i18n'
import type { FrameField, QueryResult } from '../../../model/wire'
import type { TransformStep } from '../../../transform'

export const DEBUG_ROWS = 20

const rowCount = (fields: readonly FrameField[]) => Math.max(0, ...fields.map((f) => f.values.length))

/** A cell as text: times as local date-times, numbers with at most 4 decimals, null as an en dash. */
export const debugCell = (field: FrameField, value: FrameField['values'][number], locale = currentFormatLocale()): string => {
  if (value === null || value === undefined) return '–'
  if (field.type === 'time' && typeof value === 'number') {
    const d = new Date(value)
    return Number.isNaN(d.getTime()) ? String(value) : d.toLocaleString(locale, { dateStyle: 'short', timeStyle: 'medium' })
  }
  if (typeof value === 'number') return value.toLocaleString(locale, { maximumFractionDigits: 4 })
  return String(value)
}

function FrameTable({ result }: { result: QueryResult }) {
  if (result.status !== 'ok') {
    return (
      <Group gap={6}>
        <Badge size="xs" variant="light" color={result.status === 'error' ? 'red' : 'gray'}>{result.ref}</Badge>
        <Text fz="xs" c="dimmed">{result.status === 'error' ? result.message : t('dashbuild.transform.debugForbidden')}</Text>
      </Group>
    )
  }
  const fields = result.frame.fields
  const rows = rowCount(fields)
  const shown = Math.min(rows, DEBUG_ROWS)
  return (
    <Stack gap={2}>
      <Group gap={6}>
        <Badge size="xs" variant="light">{result.ref}</Badge>
        <Text fz={11} c="dimmed">
          {rows > shown ? t('dashbuild.transform.debugRowsOf', { shown, rows }) : t('dashbuild.transform.debugRows', { count: rows })}
          {' · '}{t('dashbuild.transform.debugFields', { count: fields.length })}
        </Text>
      </Group>
      {fields.length ? (
        <ScrollArea type="auto" scrollbars="x" offsetScrollbars>
          <Table withTableBorder withColumnBorders striped verticalSpacing={2} horizontalSpacing={6} fz={11} style={{ whiteSpace: 'nowrap' }}>
            <Table.Thead>
              <Table.Tr>
                {fields.map((f, i) => (
                  <Table.Th key={i} title={f.caption && f.caption !== f.name ? f.caption : undefined}>
                    <Text span fz={11} fw={600} ff="monospace">{f.name}</Text>
                    {f.series ? <Text span fz={10} c="dimmed"> · {f.series}</Text> : null}
                  </Table.Th>
                ))}
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {Array.from({ length: shown }, (_, r) => (
                <Table.Tr key={r}>
                  {fields.map((f, i) => (
                    <Table.Td key={i} ta={f.type === 'number' ? 'right' : undefined} c={f.values[r] === null ? 'dimmed' : undefined}>{debugCell(f, f.values[r] ?? null)}</Table.Td>
                  ))}
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </ScrollArea>
      ) : null}
    </Stack>
  )
}

function Frames({ title, results }: { title: string; results: readonly QueryResult[] }) {
  return (
    <Stack gap={4}>
      <Text fz={10} fw={700} c="dimmed" tt="uppercase">{title}</Text>
      {results.length ? results.map((r, i) => <FrameTable key={`${r.ref}:${i}`} result={r} />) : <Text fz="xs" c="dimmed">{t('dashbuild.transform.debugEmpty')}</Text>}
    </Stack>
  )
}

/** Input → output of a step (undefined: no preview data yet). */
export function StepDebug({ step }: { step: TransformStep | undefined }) {
  if (!step) return <Text fz="xs" c="dimmed" data-testid="keel-dashbuild-transform-debug-view">{t('dashbuild.transform.debugNoData')}</Text>
  return (
    <Stack gap="xs" data-testid="keel-dashbuild-transform-debug-view">
      {step.issue ? <Alert color="orange" variant="light" p={6} fz="xs">{step.issue}</Alert> : null}
      {step.skipped && !step.issue ? <Text fz="xs" c="dimmed">{t('dashbuild.transform.debugSkipped')}</Text> : null}
      <Frames title={t('dashbuild.transform.debugInput')} results={step.input} />
      <Frames title={t('dashbuild.transform.debugOutput')} results={step.output} />
    </Stack>
  )
}
