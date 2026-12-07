import { ActionIcon, Button, Drawer, Group, Paper, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconArrowDown, IconArrowUp, IconPlus, IconTrash } from '@tabler/icons-react'
import { currentLocale, t } from '../../i18n/i18n'
import type { DashboardDoc } from '../model/doc'
import { addSection, moveSection, removeSection, updateSection } from './model/docOps'
import { localText, setLocalText } from './model/localText'

/** Sections (collapsible rows) of the grid: title, collapsed by default, order; removing one keeps its widgets (moved up). */
export function SectionsDrawer({ opened, doc, onChange, onClose }: { opened: boolean; doc: DashboardDoc; onChange: (doc: DashboardDoc, group?: string) => void; onClose: () => void }) {
  const locale = currentLocale()
  const sections = doc.layout.sections
  return (
    <Drawer opened={opened} onClose={onClose} position="right" size="md" title={t('dashbuild.sections')} data-testid="keel-dashbuild-sections-drawer">
      <Stack gap="sm">
        <Text fz="xs" c="dimmed">{t('dashbuild.sections.hint')}</Text>
        {sections.map((s, i) => (
          <Paper key={s.id} withBorder p="xs" radius="sm" data-testid="keel-dashbuild-section">
            <Stack gap={6}>
              <Group gap="xs" wrap="nowrap" align="flex-end">
                <TextInput size="xs" style={{ flex: 1 }} label={t('dashbuild.sections.title')} placeholder={t('dashbuild.sections.untitled')}
                  value={localText(s.title, locale)} onChange={(e) => onChange(updateSection(doc, s.id, { title: setLocalText(s.title, locale, e.currentTarget.value) || undefined }), `section.${s.id}`)} />
                <ActionIcon variant="subtle" onClick={() => onChange(moveSection(doc, s.id, -1))} disabled={i === 0} aria-label={t('dashbuild.moveUp')}><IconArrowUp size={14} /></ActionIcon>
                <ActionIcon variant="subtle" onClick={() => onChange(moveSection(doc, s.id, 1))} disabled={i === sections.length - 1} aria-label={t('dashbuild.moveDown')}><IconArrowDown size={14} /></ActionIcon>
                <ActionIcon variant="subtle" color="red" onClick={() => onChange(removeSection(doc, s.id))} disabled={sections.length < 2} aria-label={t('dashbuild.remove')}>
                  <IconTrash size={14} />
                </ActionIcon>
              </Group>
              <Group justify="space-between">
                <Switch size="xs" label={t('dashbuild.sections.collapsed')} checked={!!s.collapsed} onChange={(e) => onChange(updateSection(doc, s.id, { collapsed: e.currentTarget.checked || undefined }))} />
                <Text fz="xs" c="dimmed">{t('dashbuild.sections.count', { count: s.items.length })}</Text>
              </Group>
            </Stack>
          </Paper>
        ))}
        <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} style={{ alignSelf: 'flex-start' }}
          onClick={() => onChange(addSection(doc, t('dashbuild.sections.new')).doc)} data-testid="keel-dashbuild-section-add">
          {t('dashbuild.sections.add')}
        </Button>
      </Stack>
    </Drawer>
  )
}
