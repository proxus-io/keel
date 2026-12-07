import { parseSse } from './sse'
import type {
  ImportCommitRequest,
  ImportFileFormat,
  ImportInspection,
  ImportJob,
  ImportMapping,
  ImportParseSettings,
  ImportRowStatus,
  ImportRowsPage,
  ImportStreamEvent,
} from './importTypes'

/** The client's bound request function: method, path, body, signal, extra headers (errors throw KeelApiError). */
export type ImportSend = (
  method: string,
  path: string,
  body?: unknown,
  signal?: AbortSignal,
  headers?: Record<string, string>,
) => Promise<Response>

/** Helpers of the owning client: a raw (non-JSON) body and the Content-Disposition file name parser. */
export interface ImportApiHelpers {
  raw: (content: Blob) => unknown
  fileName: (header: string | null) => string | null
}

const seg = (value: string) => encodeURIComponent(value)

/**
 * Import with preview: upload a CSV / XLSX file, inspect it, preview a column mapping (a streamed dry run of every row), then commit
 * valid rows or all or nothing (streamed). Jobs belong to the uploading user; another user's or tenant's job is a 404.
 */
export class ImportApi {
  constructor(
    private readonly send: ImportSend,
    private readonly helpers: ImportApiHelpers,
  ) {}

  /** Uploads a file (raw body, `X-File-Name`) and returns the inspection: headers, samples, suggested mapping, members, limits. */
  async upload(entityId: string, file: Blob & { name?: string }, signal?: AbortSignal): Promise<ImportInspection> {
    const headers: Record<string, string> = { 'Content-Type': file.type || 'application/octet-stream' }
    if (file.name) headers['X-File-Name'] = encodeURIComponent(file.name)
    const response = await this.send('POST', `/data/${seg(entityId)}/import`, this.helpers.raw(file), signal, headers)
    return (await response.json()) as ImportInspection
  }

  /** Re-reads the uploaded file with other parse settings (sheet, header row, delimiter, encoding). */
  async inspect(importId: string, settings: ImportParseSettings, signal?: AbortSignal): Promise<ImportInspection> {
    const response = await this.send('POST', `/imports/${seg(importId)}/inspect`, settings, signal)
    return (await response.json()) as ImportInspection
  }

  /** An empty template of the importable members (captions as headers). */
  async template(entityId: string, format: ImportFileFormat, signal?: AbortSignal): Promise<{ blob: Blob; fileName: string }> {
    const response = await this.send('GET', `/data/${seg(entityId)}/import/template?format=${format}`, undefined, signal, { Accept: '*/*' })
    return { blob: await response.blob(), fileName: this.helpers.fileName(response.headers.get('Content-Disposition')) ?? `${entityId}-template.${format}` }
  }

  /** Previews a mapping: every row runs the save pipeline in a rolled-back transaction. Errors before the stream throw KeelApiError. */
  preview(importId: string, mapping: ImportMapping, signal?: AbortSignal): AsyncGenerator<ImportStreamEvent> {
    return this.stream(`/imports/${seg(importId)}/preview`, mapping, signal)
  }

  /** Commits the previewed mapping (the hash of the preview's result binds file, settings and mapping). */
  commit(importId: string, request: ImportCommitRequest, signal?: AbortSignal): AsyncGenerator<ImportStreamEvent> {
    return this.stream(`/imports/${seg(importId)}/commit`, request, signal)
  }

  /** A page of previewed (or committed) rows with their original cells and messages. */
  async rows(importId: string, query: { status?: ImportRowStatus | 'all'; skip?: number; take?: number } = {}, signal?: AbortSignal): Promise<ImportRowsPage> {
    const params = new URLSearchParams()
    if (query.status && query.status !== 'all') params.set('status', query.status)
    if (query.skip) params.set('skip', String(query.skip))
    if (query.take) params.set('take', String(query.take))
    const qs = params.size ? `?${params}` : ''
    const response = await this.send('GET', `/imports/${seg(importId)}/rows${qs}`, undefined, signal)
    return (await response.json()) as ImportRowsPage
  }

  /** The rows with errors as a file (original columns plus a translated "Errors" column), ready to fix and upload again. */
  async errors(importId: string, format: ImportFileFormat = 'xlsx', signal?: AbortSignal): Promise<{ blob: Blob; fileName: string }> {
    const response = await this.send('GET', `/imports/${seg(importId)}/errors?format=${format}`, undefined, signal, { Accept: '*/*' })
    return { blob: await response.blob(), fileName: this.helpers.fileName(response.headers.get('Content-Disposition')) ?? `import-errors.${format}` }
  }

  async get(importId: string, signal?: AbortSignal): Promise<ImportJob> {
    const response = await this.send('GET', `/imports/${seg(importId)}`, undefined, signal)
    return (await response.json()) as ImportJob
  }

  /** Discards the job and its file (409 while a commit runs). */
  async discard(importId: string): Promise<void> {
    await this.send('DELETE', `/imports/${seg(importId)}`)
  }

  private async *stream(path: string, body: unknown, signal?: AbortSignal): AsyncGenerator<ImportStreamEvent> {
    const response = await this.send('POST', path, body, signal, { Accept: 'text/event-stream' })
    if (!response.body) return
    for await (const message of parseSse(response.body)) {
      let data: Record<string, unknown>
      try {
        data = JSON.parse(message.data) as Record<string, unknown>
      } catch {
        continue
      }
      yield { ...data, event: message.event } as ImportStreamEvent
    }
  }
}
