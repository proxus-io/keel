import { Alert, Anchor, Button, Group, Loader, MultiSelect, NumberInput, SegmentedControl, Stack, Text, Title } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { Link } from '@tanstack/react-router'
import { useState } from 'react'
import { useMeta } from '../../api/hooks'
import { fetchGraph, type GraphDirection, type GraphNode, type GraphResult } from '../../api/graphTypes'
import type { EntityMeta } from '../../api/types'
import { useKeel } from '../../context'
import { t } from '../../i18n/i18n'
import { findEntity } from '../../model'
import { paths } from '../../shell/paths'
import { ProblemAlert } from '../common/ProblemAlert'
import { GraphCanvas } from './GraphCanvas'
import { emptyGraph, mergeGraph } from './graphModel'

interface Settings {
  relations: string[]
  direction: GraphDirection
  depth: number
}

/**
 * The graph explorer around one object: relation filter, direction and depth; the server expands breadth-first and checks security per
 * hop (objects the caller cannot read are absent and never traversed through), so the graph only ever shows what the caller may see.
 */
export function GraphExplorer({ entity, id }: { entity: EntityMeta; id: string }) {
  const meta = useMeta()
  const [settings, setSettings] = useState<Settings>({ relations: [], direction: 'both', depth: 2 })
  const options = new Map<string, string>()
  for (const e of meta.data?.entities ?? []) for (const r of e.relations ?? []) if (!options.has(r.name)) options.set(r.name, r.caption)
  const update = (patch: Partial<Settings>) => setSettings((s) => ({ ...s, ...patch }))
  return (
    <Stack gap="sm" data-testid="keel-graph">
      <Group justify="space-between" align="flex-end">
        <Title order={3}>{t('graph.title', { label: entity.caption })}</Title>
        <Anchor component={Link} to={paths.detail(entity.id, id)} fz="sm">{t('graph.openObject')}</Anchor>
      </Group>
      <Group align="flex-end" gap="sm" data-testid="keel-graph-controls">
        <MultiSelect
          label={t('graph.relations')}
          placeholder={settings.relations.length === 0 ? t('graph.allRelations') : undefined}
          data={[...options].map(([value, label]) => ({ value, label: label === value ? value : `${label} (${value})` }))}
          value={settings.relations}
          onChange={(relations) => update({ relations })}
          clearable
          searchable
          w={320}
          data-testid="keel-graph-relations"
        />
        <Stack gap={2}>
          <Text fz="sm" fw={500}>{t('graph.direction')}</Text>
          <SegmentedControl
            value={settings.direction}
            onChange={(value) => update({ direction: value as GraphDirection })}
            data={[
              { value: 'both', label: t('graph.both') },
              { value: 'out', label: t('graph.out') },
              { value: 'in', label: t('graph.in') },
            ]}
          />
        </Stack>
        <NumberInput label={t('graph.depth')} min={1} max={4} w={90} value={settings.depth} onChange={(v) => update({ depth: typeof v === 'number' ? Math.min(4, Math.max(1, v)) : 2 })} />
      </Group>
      <ExplorerGraph key={JSON.stringify(settings)} entity={entity} id={id} settings={settings} lookup={(entityId) => findEntity(meta.data, entityId)} />
    </Stack>
  )
}

interface Expansion {
  from: string
  result: GraphResult
}

/** One exploration (remounted when the settings change): the seed expansion plus the nodes expanded since. */
function ExplorerGraph({ entity, id, settings, lookup }: { entity: EntityMeta; id: string; settings: Settings; lookup: (entityId: string) => EntityMeta | undefined }) {
  const { client } = useKeel()
  const [expansions, setExpansions] = useState<Expansion[]>([])
  const [expanding, setExpanding] = useState<string | null>(null)
  const [error, setError] = useState<unknown>(null)
  const filter = { relations: settings.relations.length > 0 ? settings.relations : undefined, direction: settings.direction }
  const seed = useQuery({
    queryKey: ['keel', 'graph', 'expand', entity.id, id, settings],
    queryFn: ({ signal }) => fetchGraph(client, 'expand', { entity: entity.id, id, ...filter, depth: settings.depth, limit: 20, maxNodes: 200 }, signal),
  })
  if (seed.isPending) return <Group justify="center" mt="md"><Loader size="sm" aria-label={t('common.loading')} /></Group>
  if (seed.error) return <ProblemAlert error={seed.error} />
  let graph = mergeGraph(emptyGraph(), seed.data)
  for (const e of seed.data.nodes) if (e.depth < settings.depth) graph.expanded.add(e.id)
  for (const x of expansions) graph = mergeGraph(graph, x.result, x.from)
  const omitted = [...graph.truncated.values()].reduce((sum, c) => sum + c.omitted, 0)
  const expand = (node: GraphNode) => {
    if (expanding !== null || graph.expanded.has(node.id)) return
    setExpanding(node.id)
    setError(null)
    fetchGraph(client, 'neighbors', { entity: node.entity, id: node.id, ...filter, limit: 20 })
      .then((result) => setExpansions((list) => [...list, { from: node.id, result }]))
      .catch((e: unknown) => setError(e))
      .finally(() => setExpanding(null))
  }
  return (
    <Stack gap="sm">
      {error ? <ProblemAlert error={error} /> : null}
      <Group gap="md">
        <Text fz="sm" c="dimmed" data-testid="keel-graph-count">{t('graph.nodeCount', { nodes: graph.nodes.size, edges: graph.edges.size })}</Text>
        {expansions.length > 0 ? <Button size="compact-xs" variant="subtle" onClick={() => setExpansions([])}>{t('graph.reset')}</Button> : null}
      </Group>
      {graph.limitReached ? <Alert color="yellow" data-demo-info="" data-testid="keel-graph-limit">{t('graph.limitReached')}</Alert> : null}
      {omitted > 0 ? <Text fz="xs" c="dimmed" data-testid="keel-graph-truncated">{t('graph.truncated', { count: omitted })}</Text> : null}
      <GraphCanvas graph={graph} seed={id} lookup={lookup} onExpand={expand} expanding={expanding} />
    </Stack>
  )
}
