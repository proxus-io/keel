import { Badge, Card, SimpleGrid, Stack, Text, ThemeIcon, UnstyledButton } from '@mantine/core'
import { IconBuildingFactory2, IconChartPie, IconCpu, IconFile } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import type { ComponentType } from 'react'
import { useMeta } from '../../../api/hooks'
import { t } from '../../../i18n/i18n'
import { listWidgets } from '../../registry'
import { dashPaths } from '../dashPaths'
import { widgetCatalog } from '../model/catalog'
import { buildTemplate, TEMPLATE_IDS, type TemplateId } from '../model/templates'

const ICONS: Record<TemplateId | 'blank', ComponentType<{ size?: number }>> = {
  blank: IconFile,
  plant: IconBuildingFactory2,
  machine: IconCpu,
  kpis: IconChartPie,
}

/** Start points of a new dashboard: blank, and the starter templates this caller's data supports. */
export function TemplateCards() {
  const meta = useMeta().data
  const navigate = useNavigate()
  const catalog = widgetCatalog(listWidgets())
  const options: { id: TemplateId | 'blank'; available: boolean; widgets: number }[] = [
    { id: 'blank', available: true, widgets: 0 },
    ...TEMPLATE_IDS.map((id) => {
      const doc = buildTemplate(id, meta, '', catalog)
      return { id, available: !!doc, widgets: doc ? Object.keys(doc.elements).length : 0 }
    }),
  ]
  return (
    <SimpleGrid cols={{ base: 1, xs: 2, md: 4 }} spacing="sm" data-testid="keel-dashbuild-templates">
      {options.map((o) => {
        const Icon = ICONS[o.id]
        return (
          <UnstyledButton key={o.id} disabled={!o.available} onClick={() => void navigate({ to: dashPaths.create(o.id === 'blank' ? undefined : o.id) })}
            data-testid="keel-dashbuild-template" data-template={o.id} style={{ opacity: o.available ? 1 : 0.5 }}>
            <Card withBorder radius="md" padding="md" h="100%">
              <Stack gap={6}>
                <ThemeIcon variant="light" size={40} radius="md"><Icon size={22} /></ThemeIcon>
                <Text fw={600} fz="sm">{t(`dashbuild.template.${o.id}`)}</Text>
                <Text fz="xs" c="dimmed">{t(`dashbuild.template.${o.id}.hint`)}</Text>
                {o.id !== 'blank' ? (
                  o.available ? <Badge size="xs" variant="light" tt="none">{t('dashbuild.template.widgets', { count: o.widgets })}</Badge>
                    : <Badge size="xs" variant="default" tt="none">{t('dashbuild.template.unavailable')}</Badge>
                ) : null}
              </Stack>
            </Card>
          </UnstyledButton>
        )
      })}
    </SimpleGrid>
  )
}
