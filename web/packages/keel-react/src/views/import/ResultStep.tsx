import { Alert, Badge, Button, Group, Stack } from '@mantine/core'
import { IconDownload } from '@tabler/icons-react'
import { useState } from 'react'
import type { ImportResultCounts } from '../../api/importTypes'
import { useKeel } from '../../context'
import { formatNumber } from '../../format'
import { t } from '../../i18n/i18n'
import { saveFile } from '../list/exportRequest'
import { problemMessage } from './importModel'

const n = (value: number) => formatNumber(value, 'int64')

export interface ResultStepProps {
  importId: string
  /** The commit's counts; null when the commit failed or was interrupted. */
  result: ImportResultCounts | null
  /** Rows stored before an interruption (validOnly commits each batch). */
  committed: number
  error: string | null
}

/** Step 4: what the commit did, and the errors file when rows failed or were skipped. */
export function ResultStep({ importId, result, committed, error }: ResultStepProps) {
  const { client } = useKeel()
  const [downloadError, setDownloadError] = useState<string | null>(null)
  const rolledBack = result?.status === 'rolledBack'
  const color = !result ? 'red' : rolledBack ? 'red' : result.failed + result.skipped > 0 ? 'yellow' : 'teal'
  const title = !result
    ? committed > 0
      ? t('import.result.partial', { count: n(committed) })
      : t('import.result.failed')
    : rolledBack
      ? t('import.result.rolledBack', { count: n(result.failed) })
      : t('import.result.done')
  const errorsFile = async () => {
    try {
      const { blob, fileName } = await client.imports.errors(importId, 'xlsx')
      saveFile(blob, fileName)
    } catch (e) {
      setDownloadError(problemMessage(e))
    }
  }
  return (
    <Stack gap="sm" data-testid="keel-import-result" data-status={result?.status ?? 'failed'}>
      <Alert color={color} title={title}>
        {error}
      </Alert>
      {result ? (
        <Group gap="xs" data-testid="keel-import-result-counts">
          <Badge color="teal" variant="light">{t('import.result.created', { count: n(result.created) })}</Badge>
          <Badge color="blue" variant="light">{t('import.result.updated', { count: n(result.updated) })}</Badge>
          <Badge color="gray" variant="light">{t('import.result.unchanged', { count: n(result.unchanged) })}</Badge>
          <Badge color="red" variant="light">{t('import.result.failedRows', { count: n(result.failed) })}</Badge>
          <Badge color="yellow" variant="light">{t('import.result.skipped', { count: n(result.skipped) })}</Badge>
        </Group>
      ) : null}
      {downloadError ? <Alert color="red">{downloadError}</Alert> : null}
      {result && result.failed + result.skipped > 0 ? (
        <Button variant="default" size="xs" w="fit-content" leftSection={<IconDownload size={14} />} onClick={() => void errorsFile()}
          data-testid="keel-import-result-errors">
          {t('import.errorsFile')}
        </Button>
      ) : null}
    </Stack>
  )
}
