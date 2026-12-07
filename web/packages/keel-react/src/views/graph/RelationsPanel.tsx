import { Anchor, Badge, Button, Group, Loader, Stack, Text, Title } from '@mantine/core'
import { Link } from '@tanstack/react-router'
import { t } from '../../i18n/i18n'
import type { PanelProps } from '../../registry/registry'
import { paths } from '../../shell/paths'
import { ProblemAlert } from '../common/ProblemAlert'
import { relationGroups } from './graphModel'
import { useEntityLookup, useNeighbors } from './graphHooks'

/**
 * The Relations tab of a detail view (layout panel `panel:relations`): the object's related objects grouped by relation end, each
 * group with its count and a note when the fan-out limit left neighbors out. Only ends the caller may traverse are in `meta`, and the
 * server returns only neighbors the caller can read, so hidden objects never show up (not even as a count).
 */
export function RelationsPanel({ entity, id }: PanelProps) {
  const neighbors = useNeighbors(entity, id)
  const lookup = useEntityLookup()
  if ((entity.relations?.length ?? 0) === 0) return <Text c="dimmed" fz="sm" data-testid="keel-relations-empty">{t('graph.panelEmpty')}</Text>
  if (neighbors.isPending) return <Loader size="sm" aria-label={t('common.loading')} />
  if (neighbors.error) return <ProblemAlert error={neighbors.error} />
  const groups = relationGroups(entity, id, neighbors.data)
  return (
    <Stack gap="md" data-testid="keel-relations">
      <Group justify="flex-end">
        <Button component={Link} to={paths.graph(entity.id, id)} variant="light" size="xs" data-testid="keel-relations-explore">
          {t('graph.open')}
        </Button>
      </Group>
      {groups.length === 0 ? <Text c="dimmed" fz="sm" data-testid="keel-relations-empty">{t('graph.panelEmpty')}</Text> : null}
      {groups.map((group) => (
        <Stack key={`${group.end.relation}|${group.end.direction}`} gap={4} data-testid={`keel-relation-${group.end.name}`}>
          <Group gap="xs">
            <Title order={6}>{group.end.caption}</Title>
            <Badge size="sm" variant="light">{group.nodes.length + group.omitted}</Badge>
            <Text fz="xs" c="dimmed">{lookup(group.end.entityId)?.caption ?? group.end.entityId}</Text>
          </Group>
          <Group gap="xs" className="keel-relations-items">
            {group.nodes.map((node) => (
              <Anchor key={node.id} component={Link} to={paths.detail(node.entity, node.id)} fz="sm" data-testid="keel-relation-item">
                {node.label ?? t('graph.hidden')}
              </Anchor>
            ))}
          </Group>
          {group.omitted > 0 ? <Text fz="xs" c="dimmed" data-testid="keel-relation-more">{t('graph.more', { count: group.omitted })}</Text> : null}
        </Stack>
      ))}
    </Stack>
  )
}
