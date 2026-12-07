import type { AttachmentItem, AttachmentsMeta } from '../../api/dashboardTypes'
import { formatBytes } from '../../editors/files'
import { t } from '../../i18n/i18n'

/** Text previews show at most this many bytes (the rest is cut off with a note). */
export const TEXT_PREVIEW_BYTES = 256 * 1024

export type PreviewKind = 'image' | 'pdf' | 'text'
export type FileKind = PreviewKind | 'archive' | 'file'

const RASTER = new Set(['image/png', 'image/jpeg', 'image/gif', 'image/webp'])
const TEXT_EXTENSIONS = ['.txt', '.csv', '.tsv', '.log', '.md', '.json', '.xml', '.yaml', '.yml', '.ini']

const extensionOf = (name: string): string => {
  const dot = name.lastIndexOf('.')
  return dot > 0 ? name.slice(dot).toLowerCase() : ''
}

/**
 * What the preview may show, from the type the server sniffed from the bytes (never the browser's guess): raster images, PDF (the
 * browser's own viewer) and plain text by extension or `text/plain` (rendered as text, never as HTML). Anything else is download only.
 */
export const previewKind = (item: Pick<AttachmentItem, 'contentType' | 'fileName'>): PreviewKind | null => {
  if (RASTER.has(item.contentType)) return 'image'
  if (item.contentType === 'application/pdf') return 'pdf'
  if (item.contentType === 'text/plain' || item.contentType === 'text/csv' || TEXT_EXTENSIONS.includes(extensionOf(item.fileName))) {
    // A sniffed binary container (PDF, ZIP, images) renamed to .txt is never shown as text.
    return item.contentType === 'application/zip' ? null : 'text'
  }
  return null
}

export const fileKind = (item: Pick<AttachmentItem, 'contentType' | 'fileName'>): FileKind =>
  previewKind(item) ?? (item.contentType === 'application/zip' ? 'archive' : 'file')

/**
 * The blob to show in a preview: re-typed with the server's sniffed type (images, PDF) so the browser renders exactly that format, or
 * `text/plain` for text. The download response itself is always `application/octet-stream`.
 */
export const previewBlob = (blob: Blob, kind: PreviewKind, item: Pick<AttachmentItem, 'contentType'>): Blob =>
  new Blob([blob], { type: kind === 'pdf' ? 'application/pdf' : kind === 'image' ? item.contentType : 'text/plain;charset=utf-8' })

/** The `accept` attribute of the file input (entries are types or `.ext`); undefined = any file. */
export const acceptAttribute = (limits: Pick<AttachmentsMeta, 'accept'>): string | undefined =>
  limits.accept.length > 0 ? limits.accept.join(',') : undefined

/**
 * Client-side check before an upload (the server decides again from the bytes): size against the limit and name / type against the
 * Accept list. Returns the message to show, or null.
 */
export const checkAttachment = (limits: Pick<AttachmentsMeta, 'maxBytes' | 'accept'>, file: { name: string; size: number; type: string }): string | null => {
  if (file.size > limits.maxBytes) return t('file.tooLarge', { max: formatBytes(limits.maxBytes) })
  if (limits.accept.length === 0) return null
  const type = file.type.toLowerCase()
  const name = file.name.toLowerCase()
  return limits.accept.some((a) => (a.startsWith('.') ? name.endsWith(a) : a === type)) ? null : t('file.typeNotAllowed')
}

/** Splits a drop into the files to upload (up to the free slots) and the ones refused up front, with their reasons. */
export const planUploads = (
  limits: Pick<AttachmentsMeta, 'maxBytes' | 'accept' | 'maxCount'>,
  existing: number,
  files: readonly File[],
): { accepted: File[]; refused: { name: string; reason: string }[] } => {
  const accepted: File[] = []
  const refused: { name: string; reason: string }[] = []
  for (const file of files) {
    const problem = checkAttachment(limits, file)
    if (problem) refused.push({ name: file.name, reason: problem })
    else if (existing + accepted.length >= limits.maxCount) refused.push({ name: file.name, reason: t('attachments.tooMany', { count: limits.maxCount }) })
    else accepted.push(file)
  }
  return { accepted, refused }
}
