import { useEffect, useState } from 'react'
import type { FileInfo, FileMemberMeta, MemberMeta, Row } from '../api/types'
import { currentFormatLocale, t } from '../i18n/i18n'

/** "1.5 MB" in the UI locale (binary units, one decimal from KB). */
export const formatBytes = (bytes: number): string => {
  const units = ['B', 'KB', 'MB', 'GB']
  let value = bytes
  let unit = 0
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit++
  }
  const text = new Intl.NumberFormat(currentFormatLocale(), { maximumFractionDigits: unit === 0 ? 0 : 1 }).format(value)
  return `${text} ${units[unit]}`
}

/** The `accept` attribute of a file input for a member (raster types for image members). */
export const acceptAttribute = (rules: FileMemberMeta | undefined): string | undefined => {
  if (!rules) return undefined
  if (rules.accept.length > 0) return rules.accept.join(',')
  return rules.image ? 'image/png,image/jpeg,image/gif,image/webp' : undefined
}

const rasterTypes = new Set(['image/png', 'image/jpeg', 'image/gif', 'image/webp'])

/**
 * Client-side check before an upload (the server decides again from the bytes): size against the declared limit, type / extension
 * against Accept, raster types for image members. Returns the message to show, or null.
 */
export const checkFile = (rules: FileMemberMeta | undefined, file: { name: string; size: number; type: string }): string | null => {
  if (!rules) return null
  if (rules.maxBytes !== undefined && file.size > rules.maxBytes) return t('file.tooLarge', { max: formatBytes(rules.maxBytes) })
  const type = file.type.toLowerCase()
  const name = file.name.toLowerCase()
  if (rules.image && !rasterTypes.has(type)) return t('file.typeNotAllowed')
  if (rules.accept.length > 0 && !rules.accept.some((a) => (a.startsWith('.') ? name.endsWith(a) : a === type))) {
    return t('file.typeNotAllowed')
  }
  return null
}

/** `$files[member]` of a loaded object, when the member still holds that file. */
export const attachedInfo = (object: Row | null | undefined, member: MemberMeta, value: unknown): FileInfo | null => {
  if (!object || typeof value !== 'string' || object[member.name] !== value) return null
  const files = object.$files as Record<string, FileInfo> | undefined
  return files?.[member.name] ?? null
}

/** The id of the entity a member belongs to ("Inventory.Product.PhotoId" → "Inventory.Product"). */
export const entityIdOf = (member: MemberMeta): string => member.id.slice(0, member.id.lastIndexOf('.'))

/** Saves a blob under a file name (an object URL clicked through a temporary anchor). */
export const saveBlob = (blob: Blob, fileName: string): void => {
  const url = URL.createObjectURL(blob)
  const a = document.createElement('a')
  a.href = url
  a.download = fileName
  document.body.appendChild(a)
  a.click()
  a.remove()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

/**
 * An object URL for a blob loaded with the bearer token (an `<img src>` cannot send it), reloaded when `key` changes and revoked on
 * change / unmount. `null` key: nothing to show.
 */
export const useObjectUrl = (key: string | null, load: (signal: AbortSignal) => Promise<Blob>): { url: string | null; failed: boolean } => {
  const [state, setState] = useState<{ key: string | null; url: string | null; failed: boolean }>({ key: null, url: null, failed: false })
  useEffect(() => {
    if (!key) return
    const controller = new AbortController()
    let created: string | null = null
    load(controller.signal).then(
      (blob) => {
        if (controller.signal.aborted) return
        created = URL.createObjectURL(blob)
        setState({ key, url: created, failed: false })
      },
      () => {
        if (!controller.signal.aborted) setState({ key, url: null, failed: true })
      },
    )
    return () => {
      controller.abort()
      if (created) URL.revokeObjectURL(created)
    }
    // `load` is recreated every render; `key` identifies what it loads.
  }, [key])
  return state.key === key && key ? { url: state.url, failed: state.failed } : { url: null, failed: false }
}
