import { Alert, Button, FileButton, Group, List, Modal, Stack, Text, Textarea } from '@mantine/core'
import { IconDownload, IconUpload } from '@tabler/icons-react'
import { useState } from 'react'
import { currentLocale, t } from '../../i18n/i18n'
import type { DashboardDoc } from '../model/doc'
import { localText } from './model/localText'
import { parseDoc, type DocProblem } from './model/validate'

const fileName = (doc: DashboardDoc) =>
  `${(localText(doc.title, currentLocale()) || 'dashboard').replace(/[^\p{L}\p{N}_-]+/gu, '-').replace(/^-+|-+$/g, '') || 'dashboard'}.json`

/** Downloads the document as a JSON file. */
export const downloadDoc = (doc: DashboardDoc) => {
  const blob = new Blob([JSON.stringify(doc, null, 2)], { type: 'application/json' })
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = fileName(doc)
  a.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

export const problemText = (p: DocProblem) => t(`dashbuild.json.err.${p.code}`, { path: p.path || '/' })

/** JSON view of the document: edit with validation, export to / import from a file. Apply is one undoable step. */
export function JsonDialog({ opened, doc, onApply, onClose }: { opened: boolean; doc: DashboardDoc; onApply: (doc: DashboardDoc) => void; onClose: () => void }) {
  return (
    <Modal opened={opened} onClose={onClose} title={t('dashbuild.json')} size="xl" data-testid="keel-dashbuild-json-dialog">
      {opened ? <JsonEditor doc={doc} onApply={(next) => { onApply(next); onClose() }} onClose={onClose} /> : null}
    </Modal>
  )
}

function JsonEditor({ doc, onApply, onClose }: { doc: DashboardDoc; onApply: (doc: DashboardDoc) => void; onClose: () => void }) {
  const [text, setText] = useState(() => JSON.stringify(doc, null, 2))
  const result = parseDoc(text)
  const importFile = async (file: File | null) => {
    if (file) setText(await file.text())
  }
  return (
    <Stack gap="sm">
      <Text fz="xs" c="dimmed">{t('dashbuild.json.hint')}</Text>
      <Textarea value={text} onChange={(e) => setText(e.currentTarget.value)} autosize minRows={12} maxRows={26} spellCheck={false}
        styles={{ input: { fontFamily: 'var(--mantine-font-family-monospace)', fontSize: 12 } }} aria-label={t('dashbuild.json')}
        data-testid="keel-dashbuild-json-text" />
      {result.ok ? (
        <Text fz="xs" c="teal" data-testid="keel-dashbuild-json-valid">{t('dashbuild.json.valid')}</Text>
      ) : (
        <Alert color="red" variant="light" title={t('dashbuild.json.invalid')} data-testid="keel-dashbuild-json-problems">
          <List size="xs">
            {result.problems.slice(0, 10).map((p, i) => <List.Item key={i}>{problemText(p)}</List.Item>)}
          </List>
        </Alert>
      )}
      <Group justify="space-between">
        <Group gap="xs">
          <Button size="xs" variant="default" leftSection={<IconDownload size={14} />} onClick={() => downloadDoc(doc)} data-testid="keel-dashbuild-json-export">
            {t('dashbuild.json.export')}
          </Button>
          <FileButton onChange={(f) => void importFile(f)} accept="application/json,.json">
            {(props) => (
              <Button {...props} size="xs" variant="default" leftSection={<IconUpload size={14} />} data-testid="keel-dashbuild-json-import">
                {t('dashbuild.json.import')}
              </Button>
            )}
          </FileButton>
        </Group>
        <Group gap="xs">
          <Button size="xs" variant="default" onClick={onClose}>{t('common.cancel')}</Button>
          <Button size="xs" disabled={!result.ok} onClick={() => result.ok && onApply(result.doc)} data-testid="keel-dashbuild-json-apply">
            {t('dashbuild.json.apply')}
          </Button>
        </Group>
      </Group>
    </Stack>
  )
}
