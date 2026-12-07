import { t } from '../i18n/i18n'
import { browserTimeZone } from '../i18n/zone'
import type {
  ActionRequest,
  ActionResult,
  AffectedResult,
  ExplainRequest,
  ExplainResponse,
  ExportFormat,
  HistoryPage,
  UploadedFile,
  EntityMeta,
  GroupsPage,
  LookupPage,
  MetaDocument,
  ProblemDetails,
  QueryRequest,
  Row,
  RowsPage,
  Scalar,
  SecurityMatrix,
  ViewAsRequest,
  ViewAsSession,
  ViewLayer,
  ViewLayerKind,
  ViewOp,
  ViewVariant,
  ViewVariantState,
} from './types'
import { readOnlyMeta } from './viewAs'
import { ImportApi } from './importApi'
import type { BulkRequest, BulkResult } from './bulkTypes'
import type { SeriesRequest, SeriesResult } from './trendTypes'

/** An HTTP error from the Keel API, carrying the server's ProblemDetails when present. */
export class KeelApiError extends Error {
  readonly status: number
  readonly problem: ProblemDetails | undefined

  constructor(status: number, problem: ProblemDetails | undefined, fallback: string) {
    super(problem?.detail ?? problem?.title ?? fallback)
    this.name = 'KeelApiError'
    this.status = status
    this.problem = problem
  }

  get isNotFound(): boolean {
    return this.status === 404
  }

  get isForbidden(): boolean {
    return this.status === 403
  }

  /** 409 version mismatch: the object was changed by another user since it was loaded (If-Match failed). */
  get isConcurrencyConflict(): boolean {
    return this.status === 409 && this.problem?.code === 'concurrency'
  }

  /** Seconds of the response's Retry-After header (429 / 503), when present. */
  retryAfterSeconds: number | undefined = undefined

  /** The server's trace id of the failed request (ProblemDetails `traceId`): quote it when reporting the error. */
  get traceId(): string | undefined {
    return this.problem?.traceId || undefined
  }

  /** 503 statement timeout: the request ran longer than the server allows (`Keel:Database:StatementTimeout`). */
  get isTimeout(): boolean {
    return this.status === 503 && this.problem?.code === 'timeout'
  }

  /** Validation errors keyed by member name ("" = object-level), when the server returned a validation problem. */
  get fieldErrors(): Record<string, string[]> {
    return this.problem?.errors ?? {}
  }
}

export type TokenGetter = () => string | null | undefined | Promise<string | null | undefined>

/** Persists the last /api/meta document with its ETag so reloads revalidate with If-None-Match (304). */
export interface MetaCache {
  /** `locale` is the requested UI locale ("" = server-negotiated): each locale has its own document and ETag. */
  load(locale?: string): { etag: string; meta: MetaDocument } | null
  save(entry: { etag: string; meta: MetaDocument }, locale?: string): void
}

export interface KeelClientOptions {
  /** API base URL, e.g. "http://localhost:5080/api". */
  baseUrl: string
  getToken?: TokenGetter
  metaCache?: MetaCache
  /** Called on 401 responses (e.g. to start a new sign-in). */
  onUnauthorized?: () => void
  /** The UI locale the user chose, sent as X-Keel-Locale (undefined: the server negotiates from the claim / Accept-Language). */
  getLocale?: () => string | undefined
  /** The formatting locale (BCP-47), sent as X-Keel-Format-Locale (the server's fallback for meta.formatLocale and import detection). */
  getFormatLocale?: () => string | undefined
  /** The device's IANA zone, sent as X-Keel-Time-Zone (default: the browser's; return undefined to send none). */
  getDeviceTimeZone?: () => string | undefined
  /** The read-only view-as token (POST /security/view-as), sent as X-Keel-View-As; the meta is then cached per token, not persisted. */
  viewAsToken?: () => string | undefined
  fetch?: typeof fetch
}

export interface CreateResult {
  object: Row
  location: string | null
}

export { sessionMetaCache } from './metaCache'

const seg = (value: string) => encodeURIComponent(value)

/** The If-Match header for an object version (quoted entity tag); none without a version. */
export const ifMatch = (version: string | null | undefined): Record<string, string> | undefined =>
  version ? { 'If-Match': version.startsWith('"') ? version : `"${version}"` } : undefined

const collectionPath = (entityId: string, id: string, collection: string) =>
  `/data/${seg(entityId)}/${seg(id)}/collections/${seg(collection)}`

/** Typed client for the generic Keel endpoints (meta, data query/lookup/get/create/patch/delete, telemetry query). */
export class KeelClient {
  readonly baseUrl: string
  private readonly options: KeelClientOptions
  private readonly metaEntries = new Map<string, { etag: string; meta: MetaDocument }>()

  constructor(options: KeelClientOptions) {
    this.options = options
    this.baseUrl = options.baseUrl.replace(/\/+$/, '')
  }

  private metaEntry(locale: string): { etag: string; meta: MetaDocument } | null {
    let entry = this.metaEntries.get(locale)
    if (!entry && !locale.startsWith('viewAs:')) {
      const loaded = this.options.metaCache?.load(locale || undefined)
      if (loaded) this.metaEntries.set(locale, (entry = loaded))
    }
    return entry ?? null
  }

  /** GET /meta with ETag revalidation (per requested locale): a 304 returns the cached document. */
  async meta(signal?: AbortSignal): Promise<MetaDocument> {
    const viewAs = this.options.viewAsToken?.()
    const locale = (viewAs ? `viewAs:${viewAs}|` : '') + (this.options.getLocale?.() ?? '')
    const cached = this.metaEntry(locale)
    const headers: Record<string, string> = {}
    if (cached) headers['If-None-Match'] = cached.etag
    const response = await this.send('GET', '/meta', undefined, signal, headers)
    if (response.status === 304 && cached) return viewAs ? readOnlyMeta(cached.meta) : cached.meta
    const meta = (await response.json()) as MetaDocument
    const etag = response.headers.get('ETag')
    if (etag) {
      const entry = { etag, meta }
      this.metaEntries.set(locale, entry)
      if (!viewAs) this.options.metaCache?.save(entry, locale || undefined)
    }
    return viewAs ? readOnlyMeta(meta) : meta
  }

  /** Does this client send the view-as token (`viewAsToken` option)? Without it the UI must not offer view-as. */
  get supportsViewAs(): boolean {
    return !!this.options.viewAsToken
  }

  /** The ETag of the last meta document of the current locale, if any. */
  get metaETag(): string | null {
    const viewAs = this.options.viewAsToken?.()
    return this.metaEntry((viewAs ? `viewAs:${viewAs}|` : '') + (this.options.getLocale?.() ?? ''))?.etag ?? null
  }

  /** Rows or groups of a regular entity (POST /data/{entity}/query). */
  async query<T extends RowsPage | GroupsPage = RowsPage>(entityId: string, request: QueryRequest, signal?: AbortSignal): Promise<T> {
    return this.json<T>('POST', `/data/${seg(entityId)}/query`, request, signal)
  }

  /** Rows or groups of a telemetry entity (POST /telemetry/{entity}/query); from/to are mandatory. */
  async telemetryQuery<T extends RowsPage | GroupsPage = RowsPage>(entityId: string, request: QueryRequest, signal?: AbortSignal): Promise<T> {
    return this.json<T>('POST', `/telemetry/${seg(entityId)}/query`, request, signal)
  }

  /** Bucketed trend series of a telemetry entity (POST /telemetry/{entity}/series); gaps are null values. */
  async series(entityId: string, request: SeriesRequest, signal?: AbortSignal): Promise<SeriesResult> {
    return this.json<SeriesResult>('POST', `/telemetry/${seg(entityId)}/series`, request, signal)
  }

  /** Dispatches to the data or telemetry query endpoint by entity kind. */
  rows(entity: EntityMeta, request: QueryRequest, signal?: AbortSignal): Promise<RowsPage> {
    return entity.kind === 'telemetry'
      ? this.telemetryQuery<RowsPage>(entity.id, request, signal)
      : this.query<RowsPage>(entity.id, request, signal)
  }

  groups(entity: EntityMeta, request: QueryRequest, signal?: AbortSignal): Promise<GroupsPage> {
    return entity.kind === 'telemetry'
      ? this.telemetryQuery<GroupsPage>(entity.id, request, signal)
      : this.query<GroupsPage>(entity.id, request, signal)
  }

  /** `excludeSubtree` (tree entities): omit that node and its descendants (parent pickers). */
  lookup(entityId: string, search: string | null, take = 20, signal?: AbortSignal, excludeSubtree?: string | null): Promise<LookupPage> {
    const params = new URLSearchParams({ take: String(take) })
    if (search) params.set('search', search)
    if (excludeSubtree) params.set('excludeSubtree', excludeSubtree)
    return this.json<LookupPage>('GET', `/data/${seg(entityId)}/lookup?${params}`, undefined, signal)
  }

  /**
   * Objects a reference member may point to (POST /data/{entity}/candidates/{member}): rows of the target entity. The server binds the
   * member's data source criteria with `values` (the current form values of meta `dataSource.dependsOn`) and ANDs it with the query.
   */
  candidates(entityId: string, member: string, values: Record<string, Scalar>, request: QueryRequest, signal?: AbortSignal): Promise<RowsPage> {
    return this.json<RowsPage>('POST', `/data/${seg(entityId)}/candidates/${seg(member)}`, { this: values, query: request }, signal)
  }

  /** Tree entities: the breadcrumb of a node as the caller sees the tree (topmost visible ancestor first, parent last). */
  ancestors(entityId: string, id: string, signal?: AbortSignal): Promise<{ items: Row[] }> {
    return this.json<{ items: Row[] }>('GET', `/data/${seg(entityId)}/${seg(id)}/ancestors`, undefined, signal)
  }

  get(entityId: string, id: string, signal?: AbortSignal): Promise<Row> {
    return this.json<Row>('GET', `/data/${seg(entityId)}/${seg(id)}`, undefined, signal)
  }

  async create(entityId: string, body: Row): Promise<CreateResult> {
    const response = await this.send('POST', `/data/${seg(entityId)}`, body)
    return { object: (await response.json()) as Row, location: response.headers.get('Location') }
  }

  /** PATCH /data/{entity}/{id}; with a version the server rejects a stale write with 409 (isConcurrencyConflict). */
  patch(entityId: string, id: string, body: Row, version?: string | null): Promise<Row> {
    return this.json<Row>('PATCH', `/data/${seg(entityId)}/${seg(id)}`, body, undefined, ifMatch(version))
  }

  async delete(entityId: string, id: string, version?: string | null): Promise<void> {
    await this.send('DELETE', `/data/${seg(entityId)}/${seg(id)}`, undefined, undefined, ifMatch(version))
  }

  /** Defaults of a new object (GET /data/{entity}/new: entity logic OnCreated, nothing stored). */
  newObject(entityId: string, signal?: AbortSignal): Promise<Row> {
    return this.json<Row>('GET', `/data/${seg(entityId)}/new`, undefined, signal)
  }

  /** Bulk edit / delete (POST /data/{entity}/bulk): every row is written like a PATCH / DELETE; see {@link BulkResult}. */
  bulk(entityId: string, request: BulkRequest, signal?: AbortSignal): Promise<BulkResult> {
    return this.json<BulkResult>('POST', `/data/${seg(entityId)}/bulk`, request, signal)
  }

  /** Runs a server action (POST /actions/{actionId}) on the objects `ids`; the version applies to a single target only. */
  runAction(actionId: string, request: ActionRequest, version?: string | null): Promise<ActionResult> {
    const headers = request.ids.length === 1 ? ifMatch(version) : undefined
    return this.json<ActionResult>('POST', `/actions/${seg(actionId)}`, request, undefined, headers)
  }

  /** Element rows or groups of a collection (POST /data/{entity}/{id}/collections/{name}/query). */
  collectionQuery<T extends RowsPage | GroupsPage = RowsPage>(
    entityId: string,
    id: string,
    collection: string,
    request: QueryRequest,
    signal?: AbortSignal,
  ): Promise<T> {
    return this.json<T>('POST', `${collectionPath(entityId, id, collection)}/query`, request, signal)
  }

  /** Many-to-many: links the targets `ids` to the owner (Write on the owner, Read on every target). */
  link(entityId: string, id: string, collection: string, ids: readonly string[], version?: string | null): Promise<AffectedResult> {
    return this.json<AffectedResult>('POST', `${collectionPath(entityId, id, collection)}/link`, { ids }, undefined, ifMatch(version))
  }

  /** Many-to-many: removes the links to the targets `ids`. */
  unlink(entityId: string, id: string, collection: string, ids: readonly string[], version?: string | null): Promise<AffectedResult> {
    return this.json<AffectedResult>('POST', `${collectionPath(entityId, id, collection)}/unlink`, { ids }, undefined, ifMatch(version))
  }

  /** One page of an object's change history (GET /data/{entity}/{id}/history), newest first; `before` is the previous page's `next`. */
  history(entityId: string, id: string, options: { take?: number; before?: string | null } = {}, signal?: AbortSignal): Promise<HistoryPage> {
    const params = new URLSearchParams({ take: String(options.take ?? 50) })
    if (options.before) params.set('before', options.before)
    return this.json<HistoryPage>('GET', `/data/${seg(entityId)}/${seg(id)}/history?${params}`, undefined, signal)
  }

  /**
   * Exports rows (POST /data/{entity}/export) with the list's filter, sort and select; errors (403, 400 incl. `export.tooManyRows`)
   * arrive before any byte as KeelApiError. Returns the file and the server's file name (Content-Disposition).
   */
  async exportRows(
    entityId: string,
    format: ExportFormat,
    request: Pick<QueryRequest, 'filter' | 'sort' | 'select'>,
    options: { timeZone?: string; delimiter?: 'comma' | 'semicolon'; signal?: AbortSignal } = {},
  ): Promise<{ blob: Blob; fileName: string }> {
    const params = new URLSearchParams({ format })
    if (options.timeZone) params.set('tz', options.timeZone)
    if (options.delimiter && options.delimiter !== 'comma') params.set('delimiter', options.delimiter)
    const response = await this.send('POST', `/data/${seg(entityId)}/export?${params}`, request, options.signal)
    const fileName = fileNameOf(response.headers.get('Content-Disposition')) ?? `${entityId}.${format}`
    return { blob: await response.blob(), fileName }
  }

  /**
   * Uploads a file for a `[File]` member (POST /files?entity=&member=, raw body). The file stays pending — visible to the caller only —
   * until its id is saved in the member; the server sniffs the type and enforces the size (413) and type (400) rules.
   */
  async uploadFile(entityId: string, member: string, file: Blob & { name?: string }, signal?: AbortSignal): Promise<UploadedFile> {
    const params = new URLSearchParams({ entity: entityId, member })
    const headers: Record<string, string> = { 'Content-Type': file.type || 'application/octet-stream' }
    if (file.name) headers['X-File-Name'] = encodeURIComponent(file.name)
    const response = await this.send('POST', `/files?${params}`, new RawBody(file), signal, headers)
    return (await response.json()) as UploadedFile
  }

  /** The attached file of a member (GET /data/{entity}/{id}/files/{member}); `inline` asks for a raster image's real type (previews). */
  async fileBlob(entityId: string, id: string, member: string, options: { inline?: boolean; signal?: AbortSignal } = {}): Promise<Blob> {
    const query = options.inline ? '?inline=1' : ''
    const response = await this.send('GET', `/data/${seg(entityId)}/${seg(id)}/files/${seg(member)}${query}`, undefined, options.signal, { Accept: '*/*' })
    return response.blob()
  }

  /** The caller's own pending upload (GET /files/{fileId}), e.g. a preview before saving. */
  async pendingFileBlob(fileId: string, options: { inline?: boolean; signal?: AbortSignal } = {}): Promise<Blob> {
    const query = options.inline ? '?inline=1' : ''
    const response = await this.send('GET', `/files/${seg(fileId)}${query}`, undefined, options.signal, { Accept: '*/*' })
    return response.blob()
  }

  /** The caller's saved variants of a list view (GET /views/{viewId}/variants). */
  variants(viewId: string, signal?: AbortSignal): Promise<ViewVariant[]> {
    return this.json<ViewVariant[]>('GET', `/views/${seg(viewId)}/variants`, undefined, signal)
  }

  createVariant(viewId: string, body: { name: string; isDefault?: boolean; state: ViewVariantState }): Promise<{ id: string; version: number }> {
    return this.json('POST', `/views/${seg(viewId)}/variants`, body)
  }

  updateVariant(
    viewId: string,
    id: string,
    body: { name: string; isDefault?: boolean; state: ViewVariantState },
    version?: number | null,
  ): Promise<{ version: number }> {
    return this.json('PUT', `/views/${seg(viewId)}/variants/${seg(id)}`, body, undefined, ifMatch(version == null ? null : String(version)))
  }

  async deleteVariant(viewId: string, id: string): Promise<void> {
    await this.send('DELETE', `/views/${seg(viewId)}/variants/${seg(id)}`)
  }

  /** A stored view diff layer (tenant / role: administrators; user: the caller's own). */
  layer(viewId: string, layer: ViewLayerKind, role?: string, signal?: AbortSignal): Promise<ViewLayer> {
    return this.json<ViewLayer>('GET', layerPath(viewId, layer, role), undefined, signal)
  }

  /** Replaces a layer; the server validates the ops against the lower layers (400 lists failing ops as errors["ops[i]"]). */
  putLayer(viewId: string, layer: ViewLayerKind, ops: readonly ViewOp[], options: { role?: string; version?: number | null } = {}): Promise<{ version: number }> {
    const version = options.version == null ? null : String(options.version)
    return this.json('PUT', layerPath(viewId, layer, options.role), { ops }, undefined, ifMatch(version))
  }

  async deleteLayer(viewId: string, layer: ViewLayerKind, role?: string): Promise<void> {
    await this.send('DELETE', layerPath(viewId, layer, role))
  }

  /** Administrators: why a role set may or may not do an operation (decision, role contributions, merged SQL, object probe). */
  explain(request: ExplainRequest, signal?: AbortSignal): Promise<ExplainResponse> {
    return this.json<ExplainResponse>('POST', '/security/explain', request, signal)
  }

  /** Administrators: the role × entity matrix, plus one merged row for `combine` (ETag-revalidated by the browser cache). */
  securityMatrix(combine?: readonly string[], signal?: AbortSignal): Promise<SecurityMatrix> {
    const query = combine?.length ? `?combine=${encodeURIComponent(combine.join(','))}` : ''
    return this.json<SecurityMatrix>('GET', `/security/matrix${query}`, undefined, signal)
  }

  /** Administrators: starts an audited, read-only view-as session (the reason is stored with the audit row). */
  startViewAs(request: ViewAsRequest): Promise<ViewAsSession> {
    return this.json<ViewAsSession>('POST', '/security/view-as', request)
  }

  /**
   * Opens the change-notification stream (GET /events, `text/event-stream`) with the same headers as every other request (bearer
   * token, locale): no tokens in URLs. Resolves with the streaming response; errors (401, 404, 429/503 with Retry-After) throw
   * KeelApiError.
   */
  openEvents(signal?: AbortSignal): Promise<Response> {
    return this.send('GET', '/events', undefined, signal, { Accept: 'text/event-stream' })
  }

  private importApi: ImportApi | undefined

  /** Import with preview (upload, inspect, preview, commit, rows, errors): see {@link ImportApi}. */
  get imports(): ImportApi {
    return (this.importApi ??= new ImportApi((m, p, b, s, h) => this.send(m, p, b, s, h), { raw: (c) => new RawBody(c), fileName: fileNameOf }))
  }

  private async json<T>(method: string, path: string, body?: unknown, signal?: AbortSignal, extraHeaders?: Record<string, string>): Promise<T> {
    const response = await this.send(method, path, body, signal, extraHeaders)
    return (await response.json()) as T
  }

  /** The client's request headers (bearer token, locales, device zone, view-as) on top of `base`: for transports other than fetch (upload progress). */
  async requestHeaders(base: Record<string, string> = {}): Promise<Record<string, string>> {
    const headers: Record<string, string> = { ...base }
    const o = this.options
    const token = await o.getToken?.()
    // The device zone is the viewer zone of users without their own time.zone setting, stored as their last device zone.
    const values: [string, string | undefined][] = [['Authorization', token ? `Bearer ${token}` : undefined], ['X-Keel-Locale', o.getLocale?.()],
      ['X-Keel-Format-Locale', o.getFormatLocale?.()], ['X-Keel-Time-Zone', o.getDeviceTimeZone ? o.getDeviceTimeZone() : browserTimeZone()],
      ['X-Keel-View-As', o.viewAsToken?.()]]
    for (const [name, value] of values) if (value) headers[name] = value
    return headers
  }

  /** True when the app supplied its own fetch (tests, proxies): transports other than fetch must not be used then. */
  get customFetch(): boolean {
    return this.options.fetch !== undefined
  }

  /** Reports a 401 to the app (as {@link send} does). */
  unauthorized(): void {
    this.options.onUnauthorized?.()
  }

  /** Authenticated request with the client's headers (token, locale, view-as); errors throw KeelApiError. For framework extensions. */
  async send(
    method: string,
    path: string,
    body?: unknown,
    signal?: AbortSignal,
    extraHeaders?: Record<string, string>,
  ): Promise<Response> {
    const headers = await this.requestHeaders({ Accept: 'application/json', ...extraHeaders })
    const raw = body instanceof RawBody
    if (body !== undefined && !raw) headers['Content-Type'] = 'application/json'
    const doFetch = this.options.fetch ?? globalThis.fetch.bind(globalThis)
    const response = await doFetch(this.baseUrl + path, {
      method,
      headers,
      body: body === undefined ? undefined : raw ? body.content : JSON.stringify(body),
      signal,
    })
    if (response.ok || response.status === 304) return response
    if (response.status === 401) this.options.onUnauthorized?.()
    const error = new KeelApiError(response.status, await readProblem(response), `${response.status} ${response.statusText}`.trim())
    const retryAfter = Number(response.headers.get('Retry-After') ?? '')
    if (Number.isFinite(retryAfter) && retryAfter > 0) error.retryAfterSeconds = retryAfter
    throw error
  }
}

/** A request body sent as is (file uploads), not as JSON. */
class RawBody {
  constructor(readonly content: Blob) {}
}

/** Wraps a blob so {@link KeelClient.send} sends it as the raw body (no JSON encoding). */
export const rawBody = (content: Blob): unknown => new RawBody(content)

const layerPath = (viewId: string, layer: ViewLayerKind, role?: string) =>
  `/views/${seg(viewId)}/layers/${layer}` + (role ? `?role=${encodeURIComponent(role)}` : '')

/** The file name of a Content-Disposition header: RFC 5987 `filename*` (UTF-8) first, then the plain `filename`. */
export const fileNameOf = (header: string | null): string | null => {
  if (!header) return null
  const star = /filename\*\s*=\s*UTF-8''([^;]+)/i.exec(header)
  if (star?.[1]) {
    try {
      return decodeURIComponent(star[1].trim())
    } catch {
      // fall through to the ASCII name
    }
  }
  const plain = /filename\s*=\s*"?([^";]+)"?/i.exec(header)
  return plain?.[1]?.trim() ?? null
}

export const readProblem = async (response: Response): Promise<ProblemDetails | undefined> => {
  const type = response.headers.get('Content-Type') ?? ''
  if (!type.includes('json')) return undefined
  try {
    return (await response.json()) as ProblemDetails
  } catch {
    return undefined
  }
}

/** Human-readable message for any error thrown by the client or a mutation. */
export const errorMessage = (error: unknown): string => {
  if (error instanceof KeelApiError) {
    if (error.status === 403 && !error.problem?.detail) return t('error.forbidden')
    if (error.status === 404 && !error.problem?.detail) return t('error.notFound')
    return error.message
  }
  if (error instanceof Error) return error.message
  return String(error)
}
