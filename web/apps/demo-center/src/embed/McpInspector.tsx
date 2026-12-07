import { Alert, Badge, Button, Code, Group, NumberInput, Select, Stack, Table, Text, Title } from '@mantine/core'
import { useEffect, useState } from 'react'
import { personaFromPath, personaToken } from '../auth/personas'
import { apiOrigin } from '../config'
import { callTool, connect, connectCommand, toolEnum, toolKind, type McpCallResult, type McpTool } from './mcpClient'

const url = `${apiOrigin}/mcp`

/**
 * Demo page `/mcp` (feature integration.mcp): connects to the host's MCP server with the frame persona's token, lists the tools that
 * persona gets (trimmed by its permissions) and calls keel_describe / keel_query, showing the raw tool result.
 */
export function McpInspector() {
  const persona = personaFromPath(window.location.pathname) ?? 'admin'
  const [state, setState] = useState<{ server: string; protocol: string; tools: McpTool[] } | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [entity, setEntity] = useState<string | null>(null)
  const [take, setTake] = useState<number>(5)
  const [result, setResult] = useState<McpCallResult | null>(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    let cancelled = false
    personaToken(persona)
      .then((token) => connect(url, token))
      .then((s) => {
        if (cancelled) return
        setState(s)
        setEntity(toolEnum(s.tools, 'keel_query', 'entity')[0] ?? null)
      })
      .catch((e: unknown) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    return () => {
      cancelled = true
    }
  }, [persona])

  const run = async (tool: 'keel_describe' | 'keel_query') => {
    if (!entity) return
    setBusy(true)
    try {
      const token = await personaToken(persona)
      setResult(await callTool(url, token, tool, tool === 'keel_query' ? { entity, take } : { entity }))
    } catch (e) {
      setResult({ isError: true, content: e instanceof Error ? e.message : String(e) })
    } finally {
      setBusy(false)
    }
  }

  if (error)
    return (
      <Alert color="red" data-demo-page="mcp" data-testid="mcp-error">
        MCP server not reachable ({error}). It is enabled in the Demo Center's Development settings (Keel:Mcp:Enabled).
      </Alert>
    )
  const entities = state ? toolEnum(state.tools, 'keel_query', 'entity') : []
  return (
    <Stack gap="sm" p="xs" data-demo-page="mcp" data-testid="mcp-inspector">
      <Group justify="space-between">
        <Title order={4}>MCP inspector</Title>
        {state && (
          <Text fz="xs" c="dimmed" data-testid="mcp-server">
            {state.server} · protocol {state.protocol} · as {persona}
          </Text>
        )}
      </Group>
      <Stack gap={2}>
        <Text fz="xs" fw={600}>
          Connect an MCP client (e.g. Claude Code) with a bearer token of the user it should act as:
        </Text>
        <Code block data-testid="mcp-connect">
          {connectCommand(url)}
        </Code>
      </Stack>
      <Table withTableBorder striped data-testid="mcp-tools">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Tool</Table.Th>
            <Table.Th>Kind</Table.Th>
            <Table.Th>Entities / actions</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {state?.tools.map((t) => {
            const kind = toolKind(t)
            const scope = toolEnum([t], t.name, 'entity').length || toolEnum([t], t.name, 'action').length
            return (
              <Table.Tr key={t.name} data-testid={`mcp-tool-${t.name}`}>
                <Table.Td>
                  <Code>{t.name}</Code>
                </Table.Td>
                <Table.Td>
                  <Badge size="xs" variant="light" color={kind === 'read' ? 'teal' : kind === 'write' ? 'blue' : 'orange'}>
                    {kind}
                  </Badge>
                </Table.Td>
                <Table.Td>{scope}</Table.Td>
              </Table.Tr>
            )
          })}
        </Table.Tbody>
      </Table>
      <Group align="flex-end" gap="sm">
        <Select label="Entity" data={entities} value={entity} onChange={setEntity} searchable w={260} data-testid="mcp-entity" />
        <NumberInput label="take" min={1} max={50} value={take} onChange={(v) => setTake(Number(v) || 1)} w={90} data-testid="mcp-take" />
        <Button variant="default" onClick={() => void run('keel_describe')} loading={busy} disabled={!entity} data-testid="mcp-describe">
          keel_describe
        </Button>
        <Button onClick={() => void run('keel_query')} loading={busy} disabled={!entity} data-testid="mcp-query">
          keel_query
        </Button>
      </Group>
      {result && (
        <Stack gap={4}>
          <Text fz="xs" c={result.isError ? 'red' : 'dimmed'} data-testid="mcp-result-status">
            {result.isError ? 'isError: true' : 'isError: false'} · tool results are untrusted data
          </Text>
          <Code block mah={360} style={{ overflow: 'auto' }} data-testid="mcp-result">
            {JSON.stringify(result.content, null, 2)}
          </Code>
        </Stack>
      )}
    </Stack>
  )
}
