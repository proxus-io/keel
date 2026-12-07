import { Alert, Button, Group, Loader, Menu, Select, Stack, Text, UnstyledButton } from '@mantine/core'
import { IconDownload, IconFileSpreadsheet, IconFileTypeCsv, IconUpload } from '@tabler/icons-react'
import { useRef, useState, type DragEvent } from 'react'
import type { ImportDelimiter, ImportFileFormat, ImportInspection, ImportParseSettings } from '../../api/importTypes'
import type { EntityMeta } from '../../api/types'
import { useKeel } from '../../context'
import { formatNumber } from '../../format'
import { t } from '../../i18n/i18n'
import { saveFile } from '../list/exportRequest'
import { formatBytes, problemMessage } from './importModel'

export interface UploadStepProps {
  entity: EntityMeta
  inspection: ImportInspection | null
  onInspected: (inspection: ImportInspection) => void
}

const encodings = ['utf-8', 'utf-16', 'windows-1254', 'windows-1252', 'iso-8859-9']
const delimiters: ImportDelimiter[] = ['comma', 'semicolon', 'tab', 'pipe']
const delimiterLabel: Record<ImportDelimiter, string> = { comma: ', (comma)', semicolon: '; (semicolon)', tab: 'Tab', pipe: '| (pipe)' }

/** Step 1: drop or choose a file, or download an empty template; then pick the sheet (XLSX) or encoding and delimiter (CSV). */
export function UploadStep({ entity, inspection, onInspected }: UploadStepProps) {
  const { client } = useKeel()
  const input = useRef<HTMLInputElement>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [over, setOver] = useState(false)

  const call = async (work: () => Promise<ImportInspection>) => {
    setBusy(true)
    setError(null)
    try {
      onInspected(await work())
    } catch (e) {
      setError(problemMessage(e))
    } finally {
      setBusy(false)
    }
  }
  const upload = (file: File | undefined) => {
    if (file) void call(() => client.imports.upload(entity.id, file))
  }
  const reinspect = (settings: ImportParseSettings) => {
    if (!inspection) return
    const current: ImportParseSettings = { sheet: inspection.sheet, headerRow: inspection.headerRow }
    if (inspection.delimiter) current.delimiter = inspection.delimiter
    if (inspection.encoding) current.encoding = inspection.encoding
    void call(() => client.imports.inspect(inspection.importId, { ...current, ...settings }))
  }
  const template = async (format: ImportFileFormat) => {
    try {
      const { blob, fileName } = await client.imports.template(entity.id, format)
      saveFile(blob, fileName)
    } catch (e) {
      setError(problemMessage(e))
    }
  }
  const onDrop = (e: DragEvent) => {
    e.preventDefault()
    setOver(false)
    upload(e.dataTransfer.files[0])
  }

  return (
    <Stack gap="sm">
      <UnstyledButton
        className="keel-import-drop"
        data-over={over || undefined}
        onClick={() => input.current?.click()}
        onDragOver={(e) => {
          e.preventDefault()
          setOver(true)
        }}
        onDragLeave={() => setOver(false)}
        onDrop={onDrop}
        data-testid="keel-import-drop"
        style={{ border: '2px dashed var(--mantine-color-default-border)', borderRadius: 8, padding: 32, textAlign: 'center' }}
      >
        <Stack align="center" gap={6}>
          {busy ? <Loader size="sm" /> : <IconUpload size={28} />}
          <Text fw={500}>{busy ? t('import.uploading') : t('import.drop')}</Text>
          {inspection ? (
            <Text fz="sm" c="dimmed">
              {t('import.limits', { rows: formatNumber(inspection.limits.maxRows, 'int64'), size: formatBytes(inspection.limits.maxBytes) })}
            </Text>
          ) : null}
        </Stack>
      </UnstyledButton>
      <input
        ref={input}
        type="file"
        accept=".csv,.txt,.xlsx,text/csv,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
        hidden
        data-testid="keel-import-file"
        onChange={(e) => {
          upload(e.currentTarget.files?.[0])
          e.currentTarget.value = ''
        }}
      />
      {error ? (
        <Alert color="red" title={t('import.failedTitle')} data-testid="keel-import-upload-error">
          {error}
        </Alert>
      ) : null}
      {inspection ? (
        <Group gap="sm" align="flex-end" data-testid="keel-import-file-info">
          <Text fz="sm" fw={500}>
            {t('import.fileInfo', { file: inspection.fileName, rows: formatNumber(inspection.rowCount, 'int64') })}
          </Text>
          {inspection.sheets && inspection.sheets.length > 1 ? (
            <Select size="xs" label={t('import.sheet')} data={inspection.sheets.map((s, i) => ({ value: String(i), label: s }))}
              value={String(inspection.sheet)} onChange={(v) => v !== null && reinspect({ sheet: Number(v) })} allowDeselect={false} />
          ) : null}
          {inspection.format === 'csv' ? (
            <>
              <Select size="xs" w={150} label={t('import.encoding')} data={encodings} value={inspection.encoding ?? 'utf-8'}
                onChange={(v) => v && reinspect({ encoding: v })} allowDeselect={false} />
              <Select size="xs" w={150} label={t('import.delimiter')} data={delimiters.map((d) => ({ value: d, label: delimiterLabel[d] }))}
                value={inspection.delimiter ?? 'comma'} allowDeselect={false}
                onChange={(v) => v && reinspect({ delimiter: v as ImportDelimiter })} />
            </>
          ) : null}
          <Select size="xs" w={110} label={t('import.headerRow')} data={['1', '2', '3', '4', '5']} value={String(inspection.headerRow)}
            allowDeselect={false} onChange={(v) => v && reinspect({ headerRow: Number(v) })} />
        </Group>
      ) : null}
      <Group>
        <Menu position="bottom-start" shadow="md">
          <Menu.Target>
            <Button variant="subtle" size="xs" leftSection={<IconDownload size={14} />} data-testid="keel-import-template">
              {t('import.template')}
            </Button>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Item leftSection={<IconFileSpreadsheet size={14} />} onClick={() => void template('xlsx')} data-testid="keel-import-template-xlsx">
              {t('import.templateXlsx')}
            </Menu.Item>
            <Menu.Item leftSection={<IconFileTypeCsv size={14} />} onClick={() => void template('csv')} data-testid="keel-import-template-csv">
              {t('import.templateCsv')}
            </Menu.Item>
          </Menu.Dropdown>
        </Menu>
      </Group>
    </Stack>
  )
}
