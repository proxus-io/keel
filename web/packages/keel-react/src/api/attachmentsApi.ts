import { KeelApiError, rawBody, readProblem, type KeelClient } from './client'
import type { AttachmentItem, AttachmentList } from './dashboardTypes'
import type { ProblemDetails } from './types'

const seg = (value: string) => encodeURIComponent(value)
const base = (entityId: string, id: string) => `/data/${seg(entityId)}/${seg(id)}/attachments`

/** The attachments of an object (GET …/attachments): 404 when the caller cannot read the object or see its attachments. */
export const listAttachments = async (client: KeelClient, entityId: string, id: string, signal?: AbortSignal): Promise<AttachmentList> =>
  (await (await client.send('GET', base(entityId, id), undefined, signal)).json()) as AttachmentList

/** The bytes of one attachment (always served as a download; previews re-type them from the sniffed `contentType`). */
export const attachmentBlob = async (client: KeelClient, entityId: string, id: string, attachmentId: string, signal?: AbortSignal): Promise<Blob> =>
  (await client.send('GET', `${base(entityId, id)}/${seg(attachmentId)}`, undefined, signal, { Accept: '*/*' })).blob()

export const deleteAttachment = async (client: KeelClient, entityId: string, id: string, attachmentId: string): Promise<void> => {
  await client.send('DELETE', `${base(entityId, id)}/${seg(attachmentId)}`)
}

export interface UploadOptions {
  /** Bytes sent so far and the total (real progress from the browser's upload events). */
  onProgress?: (loaded: number, total: number) => void
  signal?: AbortSignal
}

/**
 * Uploads one file as an attachment (POST …/attachments, raw body, `X-File-Name` percent-encoded). Uses XMLHttpRequest for real upload
 * progress (fetch cannot report it); falls back to fetch when the app supplied its own fetch or there is no XHR (tests, SSR). The server
 * sniffs the type and enforces size (413), type (400) and count (400) limits.
 */
export const uploadAttachment = async (client: KeelClient, entityId: string, id: string, file: File, options: UploadOptions = {}): Promise<AttachmentItem> => {
  const headers = await client.requestHeaders({
    Accept: 'application/json',
    'Content-Type': file.type || 'application/octet-stream',
    'X-File-Name': encodeURIComponent(file.name),
  })
  const url = client.baseUrl + base(entityId, id)
  if (client.customFetch || typeof XMLHttpRequest === 'undefined') {
    const response = await client.send('POST', base(entityId, id), rawBody(file), options.signal, headers)
    options.onProgress?.(file.size, file.size)
    return (await response.json()) as AttachmentItem
  }
  return new Promise<AttachmentItem>((resolve, reject) => {
    const xhr = new XMLHttpRequest()
    xhr.open('POST', url)
    for (const [k, v] of Object.entries(headers)) xhr.setRequestHeader(k, v)
    xhr.upload.onprogress = (e) => options.onProgress?.(e.loaded, e.lengthComputable ? e.total : file.size)
    const abort = () => xhr.abort()
    options.signal?.addEventListener('abort', abort, { once: true })
    const done = () => options.signal?.removeEventListener('abort', abort)
    xhr.onerror = () => {
      done()
      reject(new KeelApiError(0, undefined, 'Network error'))
    }
    xhr.onabort = () => {
      done()
      reject(new DOMException('Aborted', 'AbortError'))
    }
    xhr.onload = () => {
      done()
      if (xhr.status >= 200 && xhr.status < 300) {
        resolve(JSON.parse(xhr.responseText) as AttachmentItem)
        return
      }
      if (xhr.status === 401) client.unauthorized()
      const response = new Response(xhr.responseText, {
        status: xhr.status,
        headers: { 'Content-Type': xhr.getResponseHeader('Content-Type') ?? '' },
      })
      void readProblem(response).then((problem: ProblemDetails | undefined) =>
        reject(new KeelApiError(xhr.status, problem, `${xhr.status} ${xhr.statusText}`.trim())))
    }
    xhr.send(file)
  })
}
