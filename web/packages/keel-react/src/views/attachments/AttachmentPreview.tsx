import { Alert, Box, Code, Group, Image, Loader, Modal, Text } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { attachmentBlob } from '../../api/attachmentsApi'
import type { AttachmentItem } from '../../api/dashboardTypes'
import { useKeel } from '../../context'
import { useObjectUrl } from '../../editors/files'
import { t } from '../../i18n/i18n'
import { previewBlob, previewKind, TEXT_PREVIEW_BYTES } from './attachmentsModel'

export interface AttachmentPreviewProps {
  entityId: string
  id: string
  /** The attachment to show; null = closed. */
  item: AttachmentItem | null
  onClose: () => void
}

/**
 * Preview of an attachment in a modal: raster images as `<img>`, PDF in the browser's built-in viewer (an iframe of a same-origin blob
 * URL typed `application/pdf` from the server-sniffed type), text as plain text (first 256 KB). The bytes are loaded with the bearer
 * token; nothing is ever rendered as HTML.
 */
export function AttachmentPreview({ entityId, id, item, onClose }: AttachmentPreviewProps) {
  const name = item ? item.fileName : ''
  return (
    <Modal opened={item !== null} onClose={onClose} size="xl" title={t('attachments.previewTitle', { name })}
      closeButtonProps={{ 'aria-label': t('common.close') }} data-testid="keel-attachment-preview">
      {item ? <PreviewBody entityId={entityId} id={id} item={item} /> : null}
    </Modal>
  )
}

function PreviewBody({ entityId, id, item }: { entityId: string; id: string; item: AttachmentItem }) {
  const { client } = useKeel()
  const kind = previewKind(item)
  const attachmentId = item.id
  const contentType = item.contentType
  const binary = kind === 'image' || kind === 'pdf'
  const url = useObjectUrl(binary ? `${entityId}/${id}/${attachmentId}` : null, async (signal) =>
    previewBlob(await attachmentBlob(client, entityId, id, attachmentId, signal), kind ?? 'text', { contentType }))
  const text = useQuery({
    queryKey: ['keel', 'attachment-text', entityId, id, attachmentId],
    queryFn: async ({ signal }) => {
      const blob = await attachmentBlob(client, entityId, id, attachmentId, signal)
      return { text: await blob.slice(0, TEXT_PREVIEW_BYTES).text(), truncated: blob.size > TEXT_PREVIEW_BYTES }
    },
    enabled: kind === 'text',
    staleTime: 60_000,
  })
  if (kind === null) return <Text c="dimmed" fz="sm">{t('attachments.noPreview')}</Text>
  if (kind === 'text') {
    if (text.isPending) return <Loader size="sm" aria-label={t('common.loading')} />
    if (text.isError) return <Alert color="red" data-demo-info>{t('attachments.previewFailed')}</Alert>
    return (
      <Box>
        <Code block mah="70vh" style={{ overflow: 'auto', whiteSpace: 'pre-wrap' }} data-testid="keel-attachment-preview-text">
          {text.data.text}
        </Code>
        {text.data.truncated ? <Text fz="xs" c="dimmed" mt={4}>{t('attachments.previewTruncated')}</Text> : null}
      </Box>
    )
  }
  if (url.failed) return <Alert color="red" data-demo-info>{t('attachments.previewFailed')}</Alert>
  if (!url.url) {
    return (
      <Group justify="center" p="lg">
        <Loader size="sm" aria-label={t('common.loading')} />
      </Group>
    )
  }
  if (kind === 'image') {
    return <Image src={url.url} alt={item.fileName} fit="contain" mah="75vh" data-testid="keel-attachment-preview-image" />
  }
  return (
    <iframe
      src={url.url}
      title={t('attachments.previewTitle', { name: item.fileName })}
      style={{ width: '100%', height: '75vh', border: 0 }}
      data-testid="keel-attachment-preview-pdf"
    />
  )
}
