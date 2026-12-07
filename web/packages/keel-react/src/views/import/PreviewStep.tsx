import { Alert, Badge, Button, Group, Progress, Radio, SegmentedControl, Stack, Table, Text, TextInput, Tooltip } from '@mantine/core'
import { IconDownload } from '@tabler/icons-react'
import { useInfiniteQuery } from '@tanstack/react-query'
import { useState } from 'react'
import type { ImportCommitMode, ImportRow, ImportRowStatus, ImportSummary, ImportWarning } from '../../api/importTypes'
import { useKeel } from '../../context'
import { formatNumber } from '../../format'
import { t } from '../../i18n/i18n'
import { saveFile } from '../list/exportRequest'
import { allOrNothingBlocked, canCommit, cellErrors, problemMessage, rowErrors, statusColor, writableRows } from './importModel'

type Filter = 'all' | 'error' | 'new' | 'update'
const PAGE = 100
const n = (value: number) => formatNumber(value, 'int64')

export interface PreviewStepProps {
  importId: string
  /** The preview's hash: a new hash refetches the rows. */
  hash: string
  summary: ImportSummary
  warnings: ImportWarning[]
  maxAtomicRows: number
  committing: boolean
  onCommit: (mode: ImportCommitMode, reason: string | undefined) => void
}

/** Step 3: the preview summary, the rows (filtered, paged) with their messages, and the commit decision. */
export function PreviewStep(p: PreviewStepProps) {
  const { client } = useKeel()
  const [filter, setFilter] = useState<Filter>(p.summary.error > 0 ? 'error' : 'all')
  const blocked = allOrNothingBlocked(p.summary, p.maxAtomicRows)
  const [mode, setMode] = useState<ImportCommitMode>('validOnly')
  const [reason, setReason] = useState('')
  const [downloadError, setDownloadError] = useState<string | null>(null)
  const rows = useInfiniteQuery({
    queryKey: ['keel', 'import', p.importId, 'rows', p.hash, filter],
    initialPageParam: 0,
    queryFn: ({ pageParam, signal }) =>
      client.imports.rows(p.importId, { status: filter as ImportRowStatus | 'all', skip: pageParam, take: PAGE }, signal),
    getNextPageParam: (last, pages) => {
      const loaded = pages.reduce((sum, page) => sum + page.rows.length, 0)
      return loaded < last.total ? loaded : undefined
    },
  })
  const columns = rows.data?.pages[0]?.columns ?? []
  const all = rows.data?.pages.flatMap((page) => page.rows) ?? []
  const effective = mode === 'allOrNothing' && blocked ? 'validOnly' : mode
  const errorsFile = async () => {
    setDownloadError(null)
    try {
      const { blob, fileName } = await client.imports.errors(p.importId, 'xlsx')
      saveFile(blob, fileName)
    } catch (e) {
      setDownloadError(problemMessage(e))
    }
  }

  return (
    <Stack gap="sm">
      <Group gap="xs" data-testid="keel-import-summary">
        <Badge color="teal" variant="light" data-testid="keel-import-summary-new">{t('import.summary.new', { count: n(p.summary.new) })}</Badge>
        <Badge color="blue" variant="light" data-testid="keel-import-summary-update">{t('import.summary.update', { count: n(p.summary.update) })}</Badge>
        <Badge color="gray" variant="light" data-testid="keel-import-summary-unchanged">{t('import.summary.unchanged', { count: n(p.summary.unchanged) })}</Badge>
        <Badge color="red" variant="light" data-testid="keel-import-summary-error">{t('import.summary.error', { count: n(p.summary.error + p.summary.failed) })}</Badge>
      </Group>
      <Text fz="sm" c="dimmed">
        {t('import.truthful')}
      </Text>
      {p.warnings.map((w, i) => (
        <Alert key={i} color="yellow" py={6} data-testid="keel-import-warning" data-code={w.code}>
          {w.message}
        </Alert>
      ))}
      <SegmentedControl size="xs" value={filter} onChange={(v) => setFilter(v as Filter)} data-testid="keel-import-filter" w="fit-content"
        data={[
          { value: 'all', label: t('import.filter.all') },
          { value: 'error', label: t('import.filter.errors') },
          { value: 'new', label: t('import.filter.new') },
          { value: 'update', label: t('import.filter.update') },
        ]} />
      <Table.ScrollContainer minWidth={600} mah={360}>
        <Table withTableBorder stickyHeader verticalSpacing={2} fz="xs" data-testid="keel-import-rows">
          <Table.Thead>
            <Table.Tr>
              <Table.Th w={56}>{t('import.row')}</Table.Th>
              <Table.Th w={100} />
              {columns.map((c) => (
                <Table.Th key={c.index} c={c.member ? undefined : 'dimmed'}>{c.header}</Table.Th>
              ))}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {all.map((row) => (
              <PreviewRow key={row.row} row={row} />
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {rows.hasNextPage ? (
        <Button variant="subtle" size="xs" w="fit-content" loading={rows.isFetchingNextPage} onClick={() => void rows.fetchNextPage()}>
          {t('import.loadMore')}
        </Button>
      ) : null}
      <Radio.Group label={t('import.mode')} value={effective} onChange={(v) => setMode(v as ImportCommitMode)} data-testid="keel-import-mode">
        <Stack gap={6} mt={4}>
          <Radio value="validOnly" label={t('import.mode.validOnly', { count: n(writableRows(p.summary)) })} data-testid="keel-import-mode-valid" />
          <Tooltip label={t('import.allOrNothingBlocked', { max: n(p.maxAtomicRows) })} disabled={!blocked}>
            <Radio value="allOrNothing" label={t('import.mode.allOrNothing')} disabled={blocked} data-testid="keel-import-mode-all" w="fit-content" />
          </Tooltip>
        </Stack>
      </Radio.Group>
      <TextInput size="xs" maw={480} label={t('import.reason')} value={reason} maxLength={500} onChange={(e) => setReason(e.currentTarget.value)} />
      {downloadError ? <Alert color="red">{downloadError}</Alert> : null}
      <Group justify="space-between">
        <Button variant="default" size="xs" leftSection={<IconDownload size={14} />} disabled={p.summary.error + p.summary.failed === 0}
          onClick={() => void errorsFile()} data-testid="keel-import-errors-file">
          {t('import.errorsFile')}
        </Button>
        <Button disabled={!canCommit(effective, p.summary, p.maxAtomicRows)} loading={p.committing} data-testid="keel-import-commit"
          onClick={() => p.onCommit(effective, reason.trim() || undefined)}>
          {t('import.commit', { count: n(writableRows(p.summary)) })}
        </Button>
      </Group>
    </Stack>
  )
}

function PreviewRow({ row }: { row: ImportRow }) {
  const messages = rowErrors(row)
  return (
    <>
      <Table.Tr data-testid={`keel-import-row-${row.row}`} data-status={row.status}>
        <Table.Td>{row.row}</Table.Td>
        <Table.Td>
          <Badge size="xs" variant="light" color={statusColor(row.status)}>
            {t(`import.status.${row.status}` as 'import.status.new')}
          </Badge>
        </Table.Td>
        {row.cells.map((cell, i) => {
          const errors = cellErrors(row, i)
          return errors.length > 0 ? (
            <Tooltip key={i} label={errors.join('\n')} multiline maw={360}>
              <Table.Td c="red" fw={500} bg="var(--mantine-color-red-light)" data-error="1" data-testid="keel-import-cell-error">
                {cell || '—'}
              </Table.Td>
            </Tooltip>
          ) : (
            <Table.Td key={i}>{cell}</Table.Td>
          )
        })}
      </Table.Tr>
      {messages.length > 0 ? (
        <Table.Tr>
          <Table.Td />
          <Table.Td colSpan={row.cells.length + 1} c="red">
            {messages.join(' · ')}
          </Table.Td>
        </Table.Tr>
      ) : null}
    </>
  )
}

/** The progress bar of a running preview or commit. */
export function RunProgress({ text, percent }: { text: string; percent: number }) {
  return (
    <Stack gap={4} data-testid="keel-import-progress">
      <Text fz="sm">{text}</Text>
      <Progress value={percent} animated />
    </Stack>
  )
}
