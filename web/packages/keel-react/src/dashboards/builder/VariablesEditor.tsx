import { ActionIcon, Badge, Button, Drawer, Group, Menu, Paper, SegmentedControl, Select, Stack, Switch, Text, TextInput } from '@mantine/core'
import { IconArrowDown, IconArrowUp, IconPlus, IconTrash } from '@tabler/icons-react'
import { useMeta } from '../../api/hooks'
import { currentLocale, t } from '../../i18n/i18n'
import { findEntity } from '../../model'
import type { ChoiceVariable, DashboardDoc, DashboardVariable, ObjectVariable } from '../model/doc'
import { FilterField } from './FilterField'
import { localText, setLocalText } from './model/localText'
import { objectEntities } from './model/queryFactory'
import { EntitySelect, MemberSelect, ObjectPicker, pickableMembers } from './pickers'

const NAME = /^[A-Za-z][A-Za-z0-9_-]{0,63}$/

export const variableNames = (doc: DashboardDoc): string[] => [...(doc.context ? ['this'] : []), ...(doc.variables ?? []).map((v) => v.name)]

const newVariable = (kind: DashboardVariable['kind'], taken: readonly string[]): DashboardVariable => {
  let n = 1
  while (taken.includes(`${kind}${n}`)) n++
  const name = `${kind}${n}`
  if (kind === 'object') return { kind, name, entity: '', default: 'first' }
  if (kind === 'choice') return { kind, name, options: [] }
  return { kind, name }
}

/** Variables of the dashboard (object / choice / text): referenced by widget filters as $name, shown in the viewer's variable bar. */
export function VariablesEditor({ opened, doc, onChange, onClose }: { opened: boolean; doc: DashboardDoc; onChange: (doc: DashboardDoc, group?: string) => void; onClose: () => void }) {
  const variables = doc.variables ?? []
  const set = (next: DashboardVariable[], group?: string) => onChange({ ...doc, variables: next.length ? next : undefined }, group)
  const update = (i: number, v: DashboardVariable, group?: string) => set(variables.map((x, j) => (j === i ? v : x)), group)
  const move = (i: number, delta: -1 | 1) => {
    const next = [...variables]
    const j = i + delta
    if (j < 0 || j >= next.length) return
    ;[next[i], next[j]] = [next[j]!, next[i]!]
    set(next)
  }
  return (
    <Drawer opened={opened} onClose={onClose} position="right" size="lg" title={t('dashbuild.variables')} data-testid="keel-dashbuild-variables-drawer">
      <Stack gap="sm">
        <Text fz="xs" c="dimmed">{t('dashbuild.variables.hint')}</Text>
        {variables.map((v, i) => (
          <Paper key={i} withBorder p="sm" radius="sm" data-testid="keel-dashbuild-variable">
            <Stack gap="xs">
              <Group justify="space-between" wrap="nowrap">
                <Group gap={6}>
                  <Badge variant="light" radius="sm" tt="none">${v.name}</Badge>
                  <Text fz="xs" c="dimmed">{t(`dashbuild.variables.kind.${v.kind}`)}</Text>
                </Group>
                <Group gap={2} wrap="nowrap">
                  <ActionIcon variant="subtle" size="sm" onClick={() => move(i, -1)} disabled={i === 0} aria-label={t('dashbuild.moveUp')}><IconArrowUp size={14} /></ActionIcon>
                  <ActionIcon variant="subtle" size="sm" onClick={() => move(i, 1)} disabled={i === variables.length - 1} aria-label={t('dashbuild.moveDown')}><IconArrowDown size={14} /></ActionIcon>
                  <ActionIcon variant="subtle" size="sm" color="red" onClick={() => set(variables.filter((_, j) => j !== i))} aria-label={t('dashbuild.remove')}><IconTrash size={14} /></ActionIcon>
                </Group>
              </Group>
              <VariableForm variable={v} doc={doc} onChange={(next, group) => update(i, next, group)} />
            </Stack>
          </Paper>
        ))}
        <Menu position="bottom-start">
          <Menu.Target>
            <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} style={{ alignSelf: 'flex-start' }} data-testid="keel-dashbuild-variable-add">
              {t('dashbuild.variables.add')}
            </Button>
          </Menu.Target>
          <Menu.Dropdown>
            {(['object', 'choice', 'text'] as const).map((kind) => (
              <Menu.Item key={kind} onClick={() => set([...variables, newVariable(kind, variableNames(doc))])} data-testid={`keel-dashbuild-variable-add-${kind}`}>
                {t(`dashbuild.variables.kind.${kind}`)}
              </Menu.Item>
            ))}
          </Menu.Dropdown>
        </Menu>
      </Stack>
    </Drawer>
  )
}

function VariableForm({ variable: v, doc, onChange }: { variable: DashboardVariable; doc: DashboardDoc; onChange: (v: DashboardVariable, group?: string) => void }) {
  const locale = currentLocale()
  const others = (doc.variables ?? []).filter((o) => o !== v)
  const nameTaken = others.some((o) => o.name === v.name) || v.name === 'this'
  return (
    <Stack gap="xs">
      <Group grow gap="xs" align="flex-start">
        <TextInput size="xs" label={t('dashbuild.variables.name')} value={v.name} onChange={(e) => onChange({ ...v, name: e.currentTarget.value }, 'var.name')}
          error={!NAME.test(v.name) ? t('dashbuild.variables.nameInvalid') : nameTaken ? t('dashbuild.variables.nameTaken') : undefined} />
        <TextInput size="xs" label={t('dashbuild.variables.label')} value={localText(v.label, locale)}
          onChange={(e) => onChange({ ...v, label: setLocalText(v.label, locale, e.currentTarget.value) || undefined }, 'var.label')} />
      </Group>
      {v.kind === 'object' ? <ObjectVariableForm v={v} doc={doc} onChange={onChange} /> : null}
      {v.kind === 'choice' ? <ChoiceVariableForm v={v} onChange={onChange} /> : null}
      {v.kind === 'text' ? (
        <TextInput size="xs" label={t('dashbuild.variables.default')} value={v.default ?? ''} onChange={(e) => onChange({ ...v, default: e.currentTarget.value || undefined }, 'var.default')} />
      ) : null}
      <Switch size="xs" label={t('dashbuild.variables.hidden')} checked={!!v.hidden} onChange={(e) => onChange({ ...v, hidden: e.currentTarget.checked || undefined })} />
    </Stack>
  )
}

function ObjectVariableForm({ v, doc, onChange }: { v: ObjectVariable; doc: DashboardDoc; onChange: (v: DashboardVariable, group?: string) => void }) {
  const meta = useMeta().data
  const entity = findEntity(meta, v.entity)
  const parents = (doc.variables ?? []).filter((o): o is ObjectVariable => o.kind === 'object' && o !== v && !!o.entity)
  const parent = parents.find((p) => p.name === v.parent)
  const parentMembers = pickableMembers(entity, (m) => !!m.reference && (!parent || m.reference === parent.entity))
  const mode = v.default === 'all' ? 'all' : Array.isArray(v.default) ? 'pick' : 'first'
  const names = variableNames(doc).filter((n) => n !== v.name)
  return (
    <Stack gap="xs">
      <EntitySelect entities={objectEntities(meta)} value={v.entity || undefined}
        onChange={(id) => onChange({ ...v, entity: id ?? '', filter: undefined, parentMember: undefined, default: 'first' })} />
      {entity ? <FilterField entity={entity} value={v.filter} variables={names} onChange={(filter) => onChange({ ...v, filter })} /> : null}
      <Group grow gap="xs">
        <Select size="xs" label={t('dashbuild.variables.parent')} clearable value={v.parent ?? null} data={parents.map((p) => ({ value: p.name, label: `$${p.name}` }))}
          onChange={(p) => onChange({ ...v, parent: p ?? undefined, parentMember: p ? v.parentMember : undefined })} />
        {v.parent ? (
          <MemberSelect members={parentMembers} value={v.parentMember} label={t('dashbuild.variables.parentMember')} onChange={(m) => onChange({ ...v, parentMember: m })} />
        ) : null}
      </Group>
      <Group gap="md">
        <Switch size="xs" label={t('dashbuild.variables.multi')} checked={!!v.multi} onChange={(e) => onChange({ ...v, multi: e.currentTarget.checked || undefined })} />
        <Switch size="xs" label={t('dashbuild.variables.includeAll')} checked={!!v.includeAll}
          onChange={(e) => onChange({ ...v, includeAll: e.currentTarget.checked || undefined, default: !e.currentTarget.checked && v.default === 'all' ? 'first' : v.default })} />
      </Group>
      <Stack gap={4}>
        <Text fz="xs" fw={500}>{t('dashbuild.variables.default')}</Text>
        <SegmentedControl size="xs" value={mode} onChange={(m) => onChange({ ...v, default: m === 'all' ? 'all' : m === 'pick' ? [] : 'first' })}
          data={[
            { value: 'first', label: t('dashbuild.variables.defaultFirst') },
            ...(v.includeAll ? [{ value: 'all', label: t('dashbuild.variables.defaultAll') }] : []),
            { value: 'pick', label: t('dashbuild.variables.defaultPick') },
          ]} />
        {mode === 'pick' && v.entity ? (
          <ObjectPicker entityId={v.entity} multiple={!!v.multi} label={t('dashbuild.variables.defaultObjects')}
            value={Array.isArray(v.default) ? v.default : []} onChange={(ids) => onChange({ ...v, default: ids })} />
        ) : null}
      </Stack>
    </Stack>
  )
}

function ChoiceVariableForm({ v, onChange }: { v: ChoiceVariable; onChange: (v: DashboardVariable, group?: string) => void }) {
  const locale = currentLocale()
  const setOption = (i: number, patch: Partial<ChoiceVariable['options'][number]>) =>
    onChange({ ...v, options: v.options.map((o, j) => (j === i ? { ...o, ...patch } : o)) }, `var.option.${i}`)
  return (
    <Stack gap="xs">
      <Text fz="xs" fw={500}>{t('dashbuild.variables.options')}</Text>
      {v.options.map((o, i) => (
        <Group key={i} gap="xs" wrap="nowrap">
          <TextInput size="xs" placeholder={t('dashbuild.variables.value')} value={o.value} onChange={(e) => setOption(i, { value: e.currentTarget.value })} style={{ flex: 1 }} />
          <TextInput size="xs" placeholder={t('dashbuild.variables.label')} value={localText(o.label, locale)} style={{ flex: 1 }}
            onChange={(e) => setOption(i, { label: setLocalText(o.label, locale, e.currentTarget.value) || undefined })} />
          <ActionIcon variant="subtle" color="red" onClick={() => onChange({ ...v, options: v.options.filter((_, j) => j !== i) })} aria-label={t('dashbuild.remove')}>
            <IconTrash size={14} />
          </ActionIcon>
        </Group>
      ))}
      <Button size="xs" variant="subtle" leftSection={<IconPlus size={14} />} style={{ alignSelf: 'flex-start' }}
        onClick={() => onChange({ ...v, options: [...v.options, { value: '' }] })}>
        {t('dashbuild.variables.addOption')}
      </Button>
      <Switch size="xs" label={t('dashbuild.variables.multi')} checked={!!v.multi} onChange={(e) => onChange({ ...v, multi: e.currentTarget.checked || undefined })} />
      <Select size="xs" label={t('dashbuild.variables.default')} clearable value={v.default?.[0] ?? null}
        data={v.options.filter((o) => o.value).map((o) => ({ value: o.value, label: localText(o.label, locale) || o.value }))}
        onChange={(d) => onChange({ ...v, default: d ? [d] : undefined })} />
    </Stack>
  )
}
