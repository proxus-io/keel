import { Anchor, Button, FileButton, Group, Input, Progress, Text } from '@mantine/core'
import { IconPaperclip, IconTrash, IconUpload } from '@tabler/icons-react'
import { useState } from 'react'
import { errorMessage } from '../api/client'
import type { FileInfo, UploadedFile } from '../api/types'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import type { EditorProps } from '../registry/registry'
import { acceptAttribute, attachedInfo, checkFile, formatBytes, saveBlob } from './files'

/** State and operations shared by the file and image editors (value = file id string, null = no file). */
export function useFileField(p: EditorProps) {
  const { client } = useKeel()
  const [uploaded, setUploaded] = useState<UploadedFile | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const value = typeof p.value === 'string' && p.value !== '' ? p.value : null
  // Pending: uploaded in this form and not (yet) saved in the object; once saved, the object's $files describe it.
  const attached = attachedInfo(p.object, p.member, value)
  const pending = uploaded !== null && uploaded.id === value && attached === null
  const info: FileInfo | null = pending ? uploaded : attached
  const objectId = p.object && p.entity.key ? (p.object[p.entity.key] as string | undefined) ?? null : null

  const upload = async (file: File | null) => {
    if (!file) return
    const problem = checkFile(p.member.file, file)
    setError(problem)
    if (problem) return
    setBusy(true)
    try {
      const result = await client.uploadFile(p.entity.id, p.member.name, file)
      setUploaded(result)
      p.onChange(result.id)
    } catch (e) {
      setError(errorMessage(e) || t('file.uploadFailed'))
    } finally {
      setBusy(false)
    }
  }

  const clear = () => {
    setError(null)
    p.onChange(null)
  }

  /** Loads the current file (own pending upload or the attached file of the saved object); null when there is nothing to load. */
  const loader = (inline: boolean): ((signal: AbortSignal) => Promise<Blob>) | null => {
    if (!value) return null
    if (pending) return (signal) => client.pendingFileBlob(value, { inline, signal })
    if (info && objectId) return (signal) => client.fileBlob(p.entity.id, objectId, p.member.name, { inline, signal })
    return null
  }

  const download = async () => {
    const load = loader(false)
    if (!load || !info) return
    try {
      saveBlob(await load(new AbortController().signal), info.fileName)
    } catch (e) {
      setError(errorMessage(e))
    }
  }

  return { value, info, pending, busy, error, upload, clear, loader, download }
}

/** Upload / replace / remove buttons (hidden when read-only) and the upload progress. */
export function FileActions({ p, field }: { p: EditorProps; field: ReturnType<typeof useFileField> }) {
  if (p.readOnly) return null
  return (
    <>
      <Group gap="xs" mt={4}>
        <FileButton onChange={(f) => void field.upload(f)} accept={acceptAttribute(p.member.file)} disabled={field.busy}>
          {(props) => (
            <Button {...props} size="xs" variant="default" leftSection={<IconUpload size={14} />} loading={field.busy}>
              {field.value ? t('file.replace') : t('file.upload')}
            </Button>
          )}
        </FileButton>
        {field.value && (
          <Button size="xs" variant="subtle" color="red" leftSection={<IconTrash size={14} />} onClick={field.clear} disabled={field.busy}>
            {t('file.remove')}
          </Button>
        )}
      </Group>
      {field.busy && <Progress value={100} animated striped size="sm" mt={6} aria-label={t('file.uploading')} />}
    </>
  )
}

/** Editor of `[File]` members (alias `file`): name and size with a download link, upload, replace, remove. */
export function FileEditor(p: EditorProps) {
  const field = useFileField(p)
  return (
    <Input.Wrapper
      labelElement="div"
      label={p.hideLabel ? undefined : p.label}
      required={p.required && !p.readOnly}
      error={field.error ?? p.error}
      description={p.description}
    >
      <Group gap="xs" wrap="nowrap" mt={4} id={p.id} role="group" aria-label={p.label} data-file-member={p.member.name}>
        <IconPaperclip size={16} aria-hidden />
        {field.info ? (
          <>
            <Anchor component="button" type="button" size="sm" onClick={() => void field.download()} title={t('file.download')}>
              {field.info.fileName}
            </Anchor>
            <Text size="xs" c="dimmed">
              {formatBytes(field.info.size)}
              {field.pending ? ` · ${t('file.pending')}` : ''}
            </Text>
          </>
        ) : (
          <Text size="sm" c="dimmed">
            {field.value ? t('file.attached') : t('file.none')}
          </Text>
        )}
      </Group>
      <FileActions p={p} field={field} />
    </Input.Wrapper>
  )
}
