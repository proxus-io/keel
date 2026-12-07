// "View data": the widget's frames as plain tables (the accessible alternative to canvas charts) with CSV export per frame.

import { Button, Group, Modal, ScrollArea, Stack, Table, Tabs, Text } from '@mantine/core'
import { IconDownload } from '@tabler/icons-react'
import { t } from '../../i18n/i18n'
import { fieldLabel, frameLength, frameToCsv } from '../data/frames'
import { formatDisplay } from '../format/display'
import type { DataFrame, QueryResult } from '../model/wire'

const MAX_ROWS = 2000

/** Downloads text as a file (CSV with a BOM so spreadsheets read UTF-8). */
export const downloadText = (name: string, text: string, type = 'text/csv;charset=utf-8'): void => {
  const blob = new Blob(['﻿', text], { type })
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = name
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

/** A file name from a widget title ("Line 1 output" → "Line-1-output-A.csv"). */
export const csvFileName = (title: string, ref: string): string =>
  `${(title || 'widget').replace(/[^\p{L}\p{N}_-]+/gu, '-').replace(/^-+|-+$/g, '').slice(0, 60) || 'widget'}-${ref}.csv`

function FrameTable({ frame }: { frame: DataFrame }) {
  const rows = Math.min(frameLength(frame), MAX_ROWS)
  return (
    <ScrollArea.Autosize mah="60vh" type="auto">
      <Table fz="xs" striped stickyHeader verticalSpacing={3} data-testid="keel-dash-data-table">
        <Table.Thead>
          <Table.Tr>{frame.fields.map((f) => <Table.Th key={f.name}>{fieldLabel(f)}{f.unit ? ` (${f.unit})` : ''}</Table.Th>)}</Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {Array.from({ length: rows }, (_, r) => (
            <Table.Tr key={r}>
              {frame.fields.map((f) => {
                const v = f.values[r] ?? null
                return <Table.Td key={f.name} className={f.type === 'number' ? 'keel-dash-num' : undefined}>{f.type === 'string' || f.type === 'id' ? String(v ?? '') : formatDisplay(v, { decimals: undefined }, { fieldType: f.type }).text}</Table.Td>
              })}
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
      {frameLength(frame) > MAX_ROWS ? <Text fz="xs" c="dimmed" p={4}>{t('dashview.data.truncated', { count: MAX_ROWS })}</Text> : null}
    </ScrollArea.Autosize>
  )
}

export function DataTableModal({ opened, onClose, title, results }: { opened: boolean; onClose: () => void; title: string; results: readonly QueryResult[] | undefined }) {
  const ok = (results ?? []).filter((r): r is Extract<QueryResult, { status: 'ok' }> => r.status === 'ok')
  return (
    <Modal opened={opened} onClose={onClose} size="xl" title={t('dashview.data.title', { title: title || t('dashview.untitled') })} data-testid="keel-dash-data-modal">
      {ok.length === 0 ? (
        <Text c="dimmed" fz="sm">{t('dashview.noData')}</Text>
      ) : (
        <Tabs defaultValue={ok[0]!.ref} keepMounted={false}>
          {ok.length > 1 ? (
            <Tabs.List>{ok.map((r) => <Tabs.Tab key={r.ref} value={r.ref}>{t('dashview.data.query', { ref: r.ref })}</Tabs.Tab>)}</Tabs.List>
          ) : null}
          {ok.map((r) => (
            <Tabs.Panel key={r.ref} value={r.ref} pt="xs">
              <Stack gap="xs">
                <Group justify="space-between">
                  <Text fz="xs" c="dimmed">{t('dashview.data.rows', { count: frameLength(r.frame) })}{r.truncated ? ` · ${t('dashview.data.serverTruncated')}` : ''}</Text>
                  <Button size="compact-xs" variant="light" leftSection={<IconDownload size={14} />} onClick={() => downloadText(csvFileName(title, r.ref), frameToCsv(r.frame))}>
                    {t('dashview.menu.csv')}
                  </Button>
                </Group>
                <FrameTable frame={r.frame} />
              </Stack>
            </Tabs.Panel>
          ))}
        </Tabs>
      )}
    </Modal>
  )
}
