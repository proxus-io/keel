/** A minimal MCP (Streamable HTTP, JSON-RPC 2.0) client for the in-page inspector of feature integration.mcp. */

export const MCP_PROTOCOL_VERSION = '2025-06-18'

export interface McpTool {
  name: string
  title?: string
  description?: string
  inputSchema: { properties?: Record<string, { enum?: string[] }> }
  annotations?: { readOnlyHint?: boolean; destructiveHint?: boolean; idempotentHint?: boolean }
}

export interface McpCallResult {
  isError: boolean
  /** The parsed text content: `{"untrusted":true,"data":..}` or `{"untrusted":true,"error":..}`. */
  content: unknown
}

export class McpError extends Error {
  constructor(
    readonly code: number,
    message: string,
  ) {
    super(message)
  }
}

let nextId = 1

/** Sends one JSON-RPC request (or a notification when `notify`) and returns its `result`; JSON-RPC errors throw {@link McpError}. */
export async function mcpRequest(url: string, token: string, method: string, params?: unknown, notify = false): Promise<unknown> {
  const body = notify ? { jsonrpc: '2.0', method, params } : { jsonrpc: '2.0', id: nextId++, method, params }
  const headers: Record<string, string> = {
    Authorization: `Bearer ${token}`,
    'Content-Type': 'application/json',
    Accept: 'application/json, text/event-stream',
  }
  if (method !== 'initialize') headers['MCP-Protocol-Version'] = MCP_PROTOCOL_VERSION
  const response = await fetch(url, { method: 'POST', headers, body: JSON.stringify(body) })
  if (response.status === 202) return undefined
  if (!response.ok) throw new McpError(response.status, `HTTP ${response.status}`)
  const message = (await response.json()) as { result?: unknown; error?: { code: number; message: string } }
  if (message.error) throw new McpError(message.error.code, message.error.message)
  return message.result
}

/** initialize + notifications/initialized, then tools/list. */
export async function connect(url: string, token: string): Promise<{ server: string; protocol: string; tools: McpTool[] }> {
  const init = (await mcpRequest(url, token, 'initialize', {
    protocolVersion: MCP_PROTOCOL_VERSION,
    capabilities: {},
    clientInfo: { name: 'keel-demo-inspector', version: '1.0.0' },
  })) as { protocolVersion: string; serverInfo: { name: string; version: string } }
  await mcpRequest(url, token, 'notifications/initialized', undefined, true)
  const list = (await mcpRequest(url, token, 'tools/list')) as { tools: McpTool[] }
  return { server: `${init.serverInfo.name} ${init.serverInfo.version}`, protocol: init.protocolVersion, tools: list.tools }
}

export async function callTool(url: string, token: string, name: string, args: Record<string, unknown>): Promise<McpCallResult> {
  const result = (await mcpRequest(url, token, 'tools/call', { name, arguments: args })) as {
    isError: boolean
    content: { type: string; text: string }[]
  }
  return { isError: result.isError, content: parseContent(result.content) }
}

/** The JSON of the first text content item (the raw text when it is not JSON). */
export const parseContent = (content: { type: string; text: string }[]): unknown => {
  const text = content.find((c) => c.type === 'text')?.text ?? ''
  try {
    return JSON.parse(text) as unknown
  } catch {
    return text
  }
}

/** The `enum` of a tool's input property (entity or action ids the caller may use); empty when the tool is not listed. */
export const toolEnum = (tools: McpTool[], tool: string, property: string): string[] =>
  tools.find((t) => t.name === tool)?.inputSchema.properties?.[property]?.enum ?? []

/** Short behavior label of a tool from its annotations. */
export const toolKind = (tool: McpTool): 'read' | 'write' | 'destructive' =>
  tool.annotations?.readOnlyHint ? 'read' : tool.annotations?.destructiveHint ? 'destructive' : 'write'

/** The `claude mcp add` command for this server (the token stays a placeholder). */
export const connectCommand = (url: string): string =>
  `claude mcp add --transport http keel ${url} --header "Authorization: Bearer <token>"`
