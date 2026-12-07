import { describe, expect, it } from 'vitest'
import { connectCommand, parseContent, toolEnum, toolKind, type McpTool } from '../../src/embed/mcpClient'

const tools: McpTool[] = [
  {
    name: 'keel_query',
    inputSchema: { properties: { entity: { enum: ['Demo.Employee', 'Demo.Order'] } } },
    annotations: { readOnlyHint: true, destructiveHint: false },
  },
  { name: 'keel_create', inputSchema: { properties: { entity: { enum: ['Demo.Order'] } } }, annotations: { destructiveHint: false } },
  { name: 'keel_delete', inputSchema: {}, annotations: { destructiveHint: true } },
]

describe('mcp inspector client', () => {
  it('reads the entity enums of the tools the caller got', () => {
    expect(toolEnum(tools, 'keel_query', 'entity')).toEqual(['Demo.Employee', 'Demo.Order'])
    expect(toolEnum(tools, 'keel_delete', 'entity')).toEqual([])
    expect(toolEnum(tools, 'keel_trend', 'entity')).toEqual([])
  })

  it('labels tools by their annotations', () => {
    expect(tools.map(toolKind)).toEqual(['read', 'write', 'destructive'])
  })

  it('parses the JSON text content and keeps plain text', () => {
    expect(parseContent([{ type: 'text', text: '{"untrusted":true,"data":{"rows":[]}}' }])).toEqual({ untrusted: true, data: { rows: [] } })
    expect(parseContent([{ type: 'text', text: 'not json' }])).toBe('not json')
    expect(parseContent([])).toBe('')
  })

  it('builds the claude mcp add command without a real token', () => {
    expect(connectCommand('http://localhost:5090/mcp')).toBe(
      'claude mcp add --transport http keel http://localhost:5090/mcp --header "Authorization: Bearer <token>"',
    )
  })
})
