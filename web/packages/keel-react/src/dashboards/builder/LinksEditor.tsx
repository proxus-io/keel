import { ActionIcon, Button, Checkbox, Group, Paper, Stack, Text, TextInput } from '@mantine/core'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import { currentLocale, t } from '../../i18n/i18n'
import type { DashboardLink } from '../model/doc'
import { localText, setLocalText } from './model/localText'

/** Links of a dashboard (header links) or a widget (drill-down templates with ${__value}, ${__id}, ${var}...). */
export function LinksEditor({ links, onChange, drilldown }: { links: readonly DashboardLink[]; onChange: (links: DashboardLink[]) => void; drilldown?: boolean }) {
  const locale = currentLocale()
  const update = (index: number, patch: Partial<DashboardLink>) => onChange(links.map((l, i) => (i === index ? { ...l, ...patch } : l)))
  return (
    <Stack gap="xs" data-testid="keel-dashbuild-links">
      <Text fz="xs" c="dimmed">{drilldown ? t('dashbuild.links.drillHint') : t('dashbuild.links.hint')}</Text>
      {links.map((link, i) => (
        <Paper key={i} withBorder p="xs" radius="sm">
          <Stack gap={6}>
            <Group gap="xs" wrap="nowrap" align="flex-end">
              <TextInput size="xs" label={t('dashbuild.links.title')} value={localText(link.title, locale)} style={{ flex: 1 }}
                onChange={(e) => update(i, { title: setLocalText(link.title, locale, e.currentTarget.value) })} />
              <ActionIcon variant="subtle" color="red" onClick={() => onChange(links.filter((_, j) => j !== i))} aria-label={t('dashbuild.remove')}>
                <IconTrash size={14} />
              </ActionIcon>
            </Group>
            <TextInput size="xs" label={t('dashbuild.links.target')} value={link.target} placeholder={drilldown ? '/Machine/${__id}' : '/_keel/d/…'}
              onChange={(e) => update(i, { target: e.currentTarget.value })} error={link.target.trim() === '' ? t('dashbuild.required') : undefined} />
            <Group gap="md">
              <Checkbox size="xs" label={t('dashbuild.links.keepTime')} checked={!!link.keepTime} onChange={(e) => update(i, { keepTime: e.currentTarget.checked || undefined })} />
              <Checkbox size="xs" label={t('dashbuild.links.keepVariables')} checked={!!link.keepVariables}
                onChange={(e) => update(i, { keepVariables: e.currentTarget.checked || undefined })} />
            </Group>
          </Stack>
        </Paper>
      ))}
      <Button size="xs" variant="subtle" leftSection={<IconPlus size={14} />} onClick={() => onChange([...links, { title: '', target: '' }])}
        style={{ alignSelf: 'flex-start' }} data-testid="keel-dashbuild-link-add">
        {t('dashbuild.links.add')}
      </Button>
    </Stack>
  )
}
