import { Badge, Button, Group, Stack, Table, Text } from '@mantine/core'
import { useComputedColorScheme } from '@mantine/core'
import { useNavigate } from '@tanstack/react-router'
import { Background, Controls, MarkerType, Position, ReactFlow, type Edge, type Node } from '@xyflow/react'
import type { GraphEdge, GraphNode, RelationMeta } from '../../api/graphTypes'
import type { EntityMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { paths } from '../../shell/paths'
import { entityColors, layoutGraph, type GraphState } from './graphModel'
import { useLatestBadges } from '../series/seriesHooks'
import { formatSeriesValue } from '../series/seriesModel'

export interface GraphCanvasProps {
  graph: GraphState
  seed: string
  /** Entity metadata by id (undefined for entities the caller cannot see). */
  lookup: (entityId: string) => EntityMeta | undefined
  /** Loads the neighbors of a node (no-op while loading or when already expanded). */
  onExpand: (node: GraphNode) => void
  /** The node being expanded. */
  expanding: string | null
}

/** The forward caption of a relation id (edges carry relation ids), from the source entity's `out` end. */
const relationCaption = (lookup: GraphCanvasProps['lookup'], graph: GraphState, edge: GraphEdge): string => {
  const source = graph.nodes.get(edge.from)
  const end: RelationMeta | undefined = source ? lookup(source.entity)?.relations?.find((r) => r.relation === edge.relation && r.direction === 'out') : undefined
  return end?.caption ?? edge.relation.slice(edge.relation.lastIndexOf('.') + 1)
}

const nodeLabel = (node: GraphNode) => node.label ?? t('graph.hidden')

/**
 * The explorer's canvas (React Flow, read-only: no dragging or connecting) with a layered layout around the seed; clicking a node loads
 * its neighbors, double-clicking opens it. Below it the same graph as a table: the keyboard and screen-reader path to every action.
 */
export function GraphCanvas({ graph, seed, lookup, onExpand, expanding }: GraphCanvasProps) {
  const navigate = useNavigate()
  const scheme = useComputedColorScheme('light', { getInitialValueInEffect: true })
  const colors = entityColors(graph)
  const latest = useLatestBadges([...graph.nodes.values()], lookup)
  const badgeText = (id: string): string | null => {
    const b = latest.get(id)
    return b ? t('series.badge', { series: b.series.caption, value: formatSeriesValue(b.value, b.series.unit) }) : null
  }
  const nodes: Node[] = layoutGraph(graph, seed).map(({ node, x, y }) => ({
    id: node.id,
    position: { x, y },
    data: {
      label: (
        <span data-testid="keel-graph-node" data-entity={node.entity}>
          {nodeLabel(node)}
          {badgeText(node.id) ? <span className="keel-graph-latest" data-testid="keel-graph-node-latest">{badgeText(node.id)}</span> : null}
        </span>
      ),
    },
    sourcePosition: Position.Right,
    targetPosition: Position.Left,
    draggable: false,
    connectable: false,
    className: `keel-graph-node keel-graph-node--${colors.get(node.entity) ?? 'gray'}${node.id === seed ? ' keel-graph-node--seed' : ''}${graph.expanded.has(node.id) ? ' keel-graph-node--expanded' : ''}`,
  }))
  const edges: Edge[] = [...graph.edges.values()].map((e) => ({
    id: `${e.relation}|${e.from}|${e.to}`,
    source: e.from,
    target: e.to,
    label: relationCaption(lookup, graph, e),
    markerEnd: { type: MarkerType.ArrowClosed },
    className: 'keel-graph-edge',
  }))
  const open = (node: GraphNode) => void navigate({ to: paths.detail(node.entity, node.id) })
  const find = (id: string) => graph.nodes.get(id)
  return (
    <Stack gap="sm">
      <div className="keel-graph-canvas" data-testid="keel-graph-canvas">
        <ReactFlow
          nodes={nodes}
          edges={edges}
          forceColorMode={scheme}
          fitView
          nodesDraggable={false}
          nodesConnectable={false}
          minZoom={0.2}
          proOptions={{ hideAttribution: true }}
          onNodeClick={(_, n) => {
            const node = find(n.id)
            if (node) onExpand(node)
          }}
          onNodeDoubleClick={(_, n) => {
            const node = find(n.id)
            if (node) open(node)
          }}
        >
          <Background />
          <Controls showInteractive={false} />
        </ReactFlow>
      </div>
      <Group gap="xs" data-testid="keel-graph-legend" aria-label={t('graph.legend')}>
        {[...colors].map(([entity, color]) => (
          <Badge key={entity} color={color} variant="light">{lookup(entity)?.caption ?? entity}</Badge>
        ))}
      </Group>
      <Table striped withTableBorder aria-label={t('graph.list')} data-testid="keel-graph-list">
        <Table.Tbody>
          {[...graph.nodes.values()].sort((a, b) => a.depth - b.depth || nodeLabel(a).localeCompare(nodeLabel(b))).map((node) => (
            <Table.Tr key={node.id} data-testid="keel-graph-row">
              <Table.Td><Badge size="xs" color={colors.get(node.entity)} variant="light">{lookup(node.entity)?.caption ?? node.entity}</Badge></Table.Td>
              <Table.Td><Text fz="sm" fw={node.id === seed ? 700 : undefined}>{nodeLabel(node)}</Text></Table.Td>
              <Table.Td><Text fz="xs" c="dimmed" data-testid="keel-graph-row-latest">{badgeText(node.id)}</Text></Table.Td>
              <Table.Td>
                <Group gap={4} justify="flex-end">
                  <Button size="compact-xs" variant="subtle" disabled={graph.expanded.has(node.id)} loading={expanding === node.id} onClick={() => onExpand(node)}>
                    {graph.expanded.has(node.id) ? t('graph.expanded') : t('graph.expand')}
                  </Button>
                  <Button size="compact-xs" variant="subtle" onClick={() => open(node)}>{t('graph.openObject')}</Button>
                </Group>
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Stack>
  )
}
