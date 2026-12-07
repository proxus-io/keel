import { Accordion, ActionIcon, Button, Group, Select, Stack, Text, TextInput } from '@mantine/core'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import { t } from '../../../i18n/i18n'
import type { DashboardWidget, FieldConfig } from '../../model/doc'
import { FieldDefaultsForm } from './FieldConfigTab'

type Override = NonNullable<FieldConfig['overrides']>[number]

const describe = (o: Override) =>
  [o.match.ref ? `${t('dashbuild.override.ref')} ${o.match.ref}` : '', o.match.field ?? '', o.match.series ?? ''].filter(Boolean).join(' · ') || t('dashbuild.override.any')

/** Per query / field / series settings on top of the defaults (e.g. another unit or color for query B). */
export function OverridesTab({ widget, onChange }: { widget: DashboardWidget; onChange: (w: DashboardWidget, group?: string) => void }) {
  const overrides = widget.fieldConfig?.overrides ?? []
  const set = (next: Override[], group?: string) =>
    onChange({ ...widget, fieldConfig: { ...widget.fieldConfig, overrides: next.length ? next : undefined } }, group)
  const update = (i: number, o: Override, group?: string) => set(overrides.map((x, j) => (j === i ? o : x)), group)
  const refs = (widget.queries ?? []).map((q) => q.ref)
  return (
    <Stack gap="sm">
      <Text fz="xs" c="dimmed">{t('dashbuild.override.hint')}</Text>
      {overrides.length ? (
        <Accordion variant="separated" multiple>
          {overrides.map((o, i) => (
            <Accordion.Item key={i} value={String(i)} data-testid="keel-dashbuild-override">
              <Accordion.Control>
                <Text fz="sm">{describe(o)}</Text>
              </Accordion.Control>
              <Accordion.Panel>
                <Stack gap="xs">
                  <Group grow gap="xs" align="flex-end">
                    <Select size="xs" label={t('dashbuild.override.ref')} data={refs} value={o.match.ref ?? null} clearable
                      onChange={(ref) => update(i, { ...o, match: { ...o.match, ref: ref ?? undefined } })} />
                    <TextInput size="xs" label={t('dashbuild.override.field')} value={o.match.field ?? ''}
                      onChange={(e) => update(i, { ...o, match: { ...o.match, field: e.currentTarget.value || undefined } }, `override.${i}.field`)} />
                    <TextInput size="xs" label={t('dashbuild.override.series')} value={o.match.series ?? ''}
                      onChange={(e) => update(i, { ...o, match: { ...o.match, series: e.currentTarget.value || undefined } }, `override.${i}.series`)} />
                  </Group>
                  <FieldDefaultsForm compact value={o.set} onChange={(s, group) => update(i, { ...o, set: s }, group && `override.${i}.${group}`)} />
                  <Group justify="flex-end">
                    <ActionIcon variant="subtle" color="red" onClick={() => set(overrides.filter((_, j) => j !== i))} aria-label={t('dashbuild.remove')}>
                      <IconTrash size={14} />
                    </ActionIcon>
                  </Group>
                </Stack>
              </Accordion.Panel>
            </Accordion.Item>
          ))}
        </Accordion>
      ) : null}
      <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} style={{ alignSelf: 'flex-start' }}
        onClick={() => set([...overrides, { match: refs[0] ? { ref: refs[0] } : {}, set: {} }])} data-testid="keel-dashbuild-override-add">
        {t('dashbuild.override.add')}
      </Button>
    </Stack>
  )
}
