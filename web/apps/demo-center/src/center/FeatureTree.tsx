import { Badge, Box, Group, NavLink, Stack, Text, TextInput } from '@mantine/core'
import { IconStarFilled } from '@tabler/icons-react'
import { Link, useParams } from '@tanstack/react-router'
import { useState } from 'react'
import { areas, features } from '../catalog/catalog'
import { searchFeatures } from '../catalog/search'
import type { FeatureStatus } from '../catalog/types'
import { useCenterI18n } from './i18n'

export const statusColor: Record<FeatureStatus, string> = { ready: 'teal', preview: 'yellow', planned: 'gray' }

/** Navigation: features grouped by area (areas.json order), with a status dot and a P1 star. */
export function FeatureTree({ onNavigate }: { onNavigate?: () => void }) {
  const { t } = useCenterI18n()
  const [query, setQuery] = useState('')
  const params = useParams({ strict: false }) as { featureId?: string }
  const visible = searchFeatures(features, query)
  return (
    <Stack gap={4}>
      <TextInput size="xs" placeholder={t('filter')} value={query} onChange={(e) => setQuery(e.currentTarget.value)} aria-label={t('filter')} mb={4} />
      {areas.map((area) => {
        const items = visible.filter((f) => f.area === area.id)
        if (items.length === 0) return null
        return (
          <Box key={area.id} mb={6}>
            <Group justify="space-between" px={6}>
              <Text fz="xs" fw={700} tt="uppercase" c="dimmed">
                {area.title}
              </Text>
              <Text fz="xs" c="dimmed">
                {items.filter((f) => f.status === 'ready').length}/{items.length}
              </Text>
            </Group>
            {items.map((f) => (
              <NavLink
                key={f.id}
                component={Link}
                to={`/f/${f.id}`}
                active={params.featureId === f.id}
                onClick={onNavigate}
                data-testid={`tree-${f.id}`}
                label={
                  <Group gap={6} wrap="nowrap">
                    <Box w={8} h={8} style={{ borderRadius: 4, flex: 'none' }} bg={statusColor[f.status]} title={t(f.status)} />
                    <Text fz="sm" truncate>
                      {f.title}
                    </Text>
                    {f.priority === 'P1' ? <IconStarFilled size={10} color="var(--mantine-color-yellow-6)" aria-label="P1" /> : null}
                    {f.status !== 'ready' ? (
                      <Badge size="xs" variant="light" color={statusColor[f.status]}>
                        {t(f.status)}
                      </Badge>
                    ) : null}
                  </Group>
                }
                py={4}
              />
            ))}
          </Box>
        )
      })}
    </Stack>
  )
}
