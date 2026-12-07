import { ActionIcon, Alert, Box, Button, Group, Loader, Modal, Paper, Progress, Stack, Text, Tooltip, UnstyledButton } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconDownload, IconEye, IconFile, IconFileText, IconFileTypePdf, IconFileZip, IconPhoto, IconTrash, IconUpload, IconX } from '@tabler/icons-react'
import { useRef, useState, type DragEvent } from 'react'
import { attachmentBlob } from '../../api/attachmentsApi'
import { errorMessage } from '../../api/client'
import type { AttachmentItem } from '../../api/dashboardTypes'
import { useKeel } from '../../context'
import { formatBytes, saveBlob } from '../../editors/files'
import { formatDateTime } from '../../format'
import { t } from '../../i18n/i18n'
import type { PanelProps } from '../../registry/registry'
import { AttachmentPreview } from './AttachmentPreview'
import { acceptAttribute, fileKind, previewKind, type FileKind } from './attachmentsModel'
import { useAttachments } from './useAttachments'

const kindIcons: Record<FileKind, typeof IconFile> = {
  image: IconPhoto,
  pdf: IconFileTypePdf,
  text: IconFileText,
  archive: IconFileZip,
  file: IconFile,
}

/**
 * The attachments of a saved object (`panel:attachments`, the generated "Attachments" tab of `[Attachments]` entities): a drop zone
 * (several files, real progress, cancellable), the list with type icon, size, uploader and date, preview, download and remove with
 * confirmation. Adding / removing needs write access to the object; the server enforces every limit again.
 */
export function AttachmentsPanel({ entity, id }: PanelProps) {
  const limits = entity.attachments
  if (!limits) return null
  return <AttachmentsBody entityId={entity.id} caption={entity.caption} id={id} limits={limits} />
}

function AttachmentsBody({ entityId, caption, id, limits }: {
  entityId: string; caption: string; id: string; limits: NonNullable<PanelProps['entity']['attachments']>
}) {
  const { client } = useKeel()
  const { list, uploads, upload, cancel, remove } = useAttachments(entityId, id, limits)
  const [preview, setPreview] = useState<AttachmentItem | null>(null)
  const [confirm, setConfirm] = useState<AttachmentItem | null>(null)
  const [dragging, setDragging] = useState(false)
  const input = useRef<HTMLInputElement>(null)
  const current = list.data ?? limits
  const canChange = limits.canChange && current.canChange

  const onDrop = (e: DragEvent<HTMLElement>) => {
    e.preventDefault()
    setDragging(false)
    if (canChange && e.dataTransfer.files.length > 0) void upload(Array.from(e.dataTransfer.files))
  }
  const download = async (item: AttachmentItem) => {
    try {
      saveBlob(await attachmentBlob(client, entityId, id, item.id), item.fileName)
    } catch (e) {
      notifications.show({ color: 'red', message: errorMessage(e) })
    }
  }
  const confirmed = confirm

  return (
    <Stack gap="sm" role="region" aria-label={t('attachments.region', { entity: caption })} data-testid="keel-attachments">
      {canChange ? (
        <UnstyledButton
          onClick={() => input.current?.click()}
          onDragOver={(e) => { e.preventDefault(); setDragging(true) }}
          onDragLeave={() => setDragging(false)}
          onDrop={onDrop}
          data-testid="keel-attachments-dropzone"
          data-active={dragging || undefined}
        >
          <Paper withBorder p="md" radius="md" style={{ borderStyle: 'dashed', borderColor: dragging ? 'var(--mantine-primary-color-filled)' : undefined }}>
            <Group justify="center" gap="sm">
              <IconUpload size={20} aria-hidden />
              <Box>
                <Text fz="sm" fw={500}>{dragging ? t('attachments.dropActive') : t('attachments.drop')}</Text>
                <Text fz="xs" c="dimmed">{t('attachments.limits', { count: current.maxCount, size: formatBytes(current.maxBytes) })}</Text>
                {current.accept.length > 0 ? <Text fz="xs" c="dimmed">{t('attachments.accepts', { types: current.accept.join(', ') })}</Text> : null}
              </Box>
            </Group>
          </Paper>
        </UnstyledButton>
      ) : list.data ? (
        <Text fz="sm" c="dimmed" data-testid="keel-attachments-readonly">{t('attachments.readOnly')}</Text>
      ) : null}

      {canChange ? (
        <input
          ref={input}
          type="file"
          multiple
          hidden
          accept={acceptAttribute(current)}
          data-testid="keel-attachments-input"
          onChange={(e) => {
            const files = e.currentTarget.files ? Array.from(e.currentTarget.files) : []
            e.currentTarget.value = ''
            if (files.length > 0) void upload(files)
          }}
        />
      ) : null}

      {uploads.map((u) => (
        <Group key={u.key} gap="sm" wrap="nowrap" data-testid="keel-attachment-upload">
          <Box style={{ flex: 1, minWidth: 0 }}>
            <Text fz="sm" truncate>{t('attachments.uploading', { name: u.name })}</Text>
            <Progress value={u.total > 0 ? (u.loaded / u.total) * 100 : 0} size="sm" aria-label={t('attachments.uploading', { name: u.name })} />
          </Box>
          <ActionIcon variant="subtle" color="gray" aria-label={t('attachments.cancelUpload', { name: u.name })} onClick={() => cancel(u.key)}>
            <IconX size={16} />
          </ActionIcon>
        </Group>
      ))}

      {list.isPending ? <Loader size="sm" aria-label={t('common.loading')} /> : null}
      {list.isError ? <Alert color="red">{errorMessage(list.error)}</Alert> : null}
      {list.data && list.data.items.length === 0 && uploads.length === 0 ? (
        <Text fz="sm" c="dimmed" data-testid="keel-attachments-empty">{t('attachments.empty')}</Text>
      ) : null}
      {list.data?.items.map((item) => {
        const Icon = kindIcons[fileKind(item)]
        const viewable = previewKind(item) !== null
        return (
          <Group key={item.id} gap="sm" wrap="nowrap" data-testid="keel-attachment-row" data-name={item.fileName}>
            <Icon size={22} aria-hidden />
            <Box style={{ flex: 1, minWidth: 0 }}>
              <Text fz="sm" fw={500} truncate>{item.fileName}</Text>
              <Text fz="xs" c="dimmed">
                {formatBytes(item.size)} · {t('attachments.byOn', { user: item.createdBy.name, date: formatDateTime(item.createdAt) })}
              </Text>
            </Box>
            {viewable ? (
              <Tooltip label={t('attachments.preview', { name: item.fileName })}>
                <ActionIcon variant="subtle" aria-label={t('attachments.preview', { name: item.fileName })} onClick={() => setPreview(item)}
                  data-testid="keel-attachment-preview-button">
                  <IconEye size={16} />
                </ActionIcon>
              </Tooltip>
            ) : null}
            <Tooltip label={t('attachments.download', { name: item.fileName })}>
              <ActionIcon variant="subtle" aria-label={t('attachments.download', { name: item.fileName })} onClick={() => void download(item)}
                data-testid="keel-attachment-download">
                <IconDownload size={16} />
              </ActionIcon>
            </Tooltip>
            {canChange ? (
              <Tooltip label={t('attachments.delete', { name: item.fileName })}>
                <ActionIcon variant="subtle" color="red" aria-label={t('attachments.delete', { name: item.fileName })} onClick={() => setConfirm(item)}
                  data-testid="keel-attachment-delete">
                  <IconTrash size={16} />
                </ActionIcon>
              </Tooltip>
            ) : null}
          </Group>
        )
      })}

      <AttachmentPreview entityId={entityId} id={id} item={preview} onClose={() => setPreview(null)} />
      <Modal opened={confirmed !== null} onClose={() => setConfirm(null)} title={t('attachments.deleteTitle')}
        closeButtonProps={{ 'aria-label': t('common.close') }} data-testid="keel-attachment-delete-confirm">
        <Text fz="sm">{t('attachments.deleteConfirm', { name: confirmed ? confirmed.fileName : '' })}</Text>
        <Group justify="flex-end" mt="md">
          <Button variant="default" onClick={() => setConfirm(null)}>{t('common.cancel')}</Button>
          <Button
            color="red"
            loading={remove.isPending}
            data-testid="keel-attachment-delete-ok"
            onClick={() => {
              if (confirmed) remove.mutate(confirmed, { onSettled: () => setConfirm(null) })
            }}
          >
            {t('common.delete')}
          </Button>
        </Group>
      </Modal>
    </Stack>
  )
}
