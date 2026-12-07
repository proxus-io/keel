import { ActionIcon, Alert, Button, Code, Group, Modal, Paper, Select, Stack, Text } from '@mantine/core'
import { IconFilter, IconPlus, IconTrash } from '@tabler/icons-react'
import { useState } from 'react'
import { useMeta } from '../../api/hooks'
import { useObjectSets } from '../../api/objectSetsApi'
import type { EntityMeta } from '../../api/types'
import { t } from '../../i18n/i18n'
import { setChoices } from '../../objectSets/objectSetModel'
import { FilterBuilder } from '../../views/list/filterBuilder/FilterBuilder'
import { filterScope } from '../../views/list/filterBuilder/filterScope'
import { compileFilter, describeFilter, emptyGroup, filterFields, invalidConditions, withinLimits, type FilterGroup } from '../../views/list/filterBuilder/filterTree'
import { criteriaToFilter } from '../../views/list/filterBuilder/fromCriteria'
import type { DashCriteria } from '../model/doc'
import { joinCriteria, PARAM_OPS, splitCriteria, type ParamCondition } from './model/queryModel'
import { MemberSelect, pickableMembers } from './pickers'

/**
 * A widget / variable filter: the list views' criteria builder (AND / OR / NOT, related conditions, object sets) plus conditions whose
 * value is a dashboard variable ("Machine in $machine"), substituted by the server for the viewer.
 */
export function FilterField({ entity, value, onChange, variables }: {
  entity: EntityMeta
  value: DashCriteria | undefined
  onChange: (next: DashCriteria | undefined) => void
  /** Variable names offered as values ('this' on context dashboards). */
  variables: readonly string[]
}) {
  const meta = useMeta().data
  const [opened, setOpened] = useState(false)
  const fields = filterFields(entity)
  const scope = filterScope(meta, entity)
  const split = splitCriteria(value)
  const decoded = split.criteria ? criteriaToFilter(split.criteria, fields, { scope }) : { group: null, dropped: 0 }
  const parts = [
    decoded.group ? describeFilter(decoded.group, fields, false, scope) : split.criteria ? t('dashbuild.filter.custom') : '',
    ...split.params.map((p) => `${entity.members.find((m) => m.name === p.field)?.caption ?? p.field} ${t(`dashbuild.filter.op.${p.op}`)} $${p.param}`),
  ].filter(Boolean)
  return (
    <Stack gap={4}>
      <Text fz="xs" fw={500}>{t('dashbuild.filter')}</Text>
      <Group gap="xs" wrap="nowrap">
        <Button size="xs" variant={value ? 'light' : 'default'} leftSection={<IconFilter size={14} />} onClick={() => setOpened(true)}
          style={{ flex: 1, minWidth: 0 }} justify="flex-start" data-testid="keel-dashbuild-filter">
          <Text fz="xs" truncate>{parts.length ? parts.join(' · ') : t('dashbuild.filter.none')}</Text>
        </Button>
        {value ? (
          <ActionIcon variant="subtle" onClick={() => onChange(undefined)} aria-label={t('dashbuild.filter.clear')}><IconTrash size={14} /></ActionIcon>
        ) : null}
      </Group>
      <Modal opened={opened} onClose={() => setOpened(false)} title={t('dashbuild.filter.title', { entity: entity.caption })} size="xl">
        {opened ? (
          <FilterEditor entity={entity} initial={split} editable={decoded.dropped === 0} initialGroup={decoded.group} variables={variables}
            onCancel={() => setOpened(false)} onSave={(next) => { onChange(next); setOpened(false) }} />
        ) : null}
      </Modal>
    </Stack>
  )
}

function FilterEditor({ entity, initial, initialGroup, editable, variables, onSave, onCancel }: {
  entity: EntityMeta
  initial: ReturnType<typeof splitCriteria>
  initialGroup: FilterGroup | null
  editable: boolean
  variables: readonly string[]
  onSave: (next: DashCriteria | undefined) => void
  onCancel: () => void
}) {
  const meta = useMeta().data
  const sets = useObjectSets(entity.id)
  const fields = filterFields(entity)
  const scope = filterScope(meta, entity)
  const [group, setGroup] = useState<FilterGroup>(() => initialGroup ?? emptyGroup('and'))
  const [params, setParams] = useState<ParamCondition[]>(initial.params)
  const [checked, setChecked] = useState(false)
  const invalid = editable ? invalidConditions(group, fields, scope) : new Set<string>()
  const members = pickableMembers(entity, (m) => m.filterable)
  const save = () => {
    setChecked(true)
    if (invalid.size > 0 || (editable && !withinLimits(group))) return
    const criteria = editable ? compileFilter(group, fields, scope) : initial.criteria
    onSave(joinCriteria(criteria, params))
  }
  const setParam = (i: number, patch: Partial<ParamCondition>) => setParams(params.map((p, j) => (j === i ? { ...p, ...patch } : p)))
  return (
    <Stack gap="sm">
      {editable ? (
        <FilterBuilder value={group} onChange={setGroup} fields={fields} scope={scope} invalid={checked ? invalid : new Set<string>()}
          sets={setChoices(sets.data?.sets, entity.id)} />
      ) : (
        <Alert color="gray" variant="light" title={t('dashbuild.filter.custom')}>
          <Code block>{JSON.stringify(initial.criteria, null, 2)}</Code>
        </Alert>
      )}
      <Paper withBorder p="xs" radius="sm">
        <Stack gap="xs">
          <Text fz="sm" fw={500}>{t('dashbuild.filter.variables')}</Text>
          <Text fz="xs" c="dimmed">{t('dashbuild.filter.variablesHint')}</Text>
          {params.map((p, i) => (
            <Group key={i} gap="xs" wrap="nowrap" align="flex-end" data-testid="keel-dashbuild-param-row">
              <MemberSelect members={members} value={p.field || undefined} onChange={(field) => setParam(i, { field: field ?? '' })} label={t('dashbuild.filter.field')} />
              <Select size="xs" label={t('dashbuild.filter.operator')} w={120} value={p.op}
                data={PARAM_OPS.map((op) => ({ value: op, label: t(`dashbuild.filter.op.${op}`) }))} onChange={(op) => op && setParam(i, { op })} />
              <Select size="xs" label={t('dashbuild.filter.variable')} w={160} value={p.param || null}
                data={variables.map((v) => ({ value: v, label: `$${v}` }))} onChange={(param) => setParam(i, { param: param ?? '' })} />
              <ActionIcon variant="subtle" color="red" mb={4} onClick={() => setParams(params.filter((_, j) => j !== i))} aria-label={t('dashbuild.remove')}>
                <IconTrash size={14} />
              </ActionIcon>
            </Group>
          ))}
          <Button size="xs" variant="subtle" leftSection={<IconPlus size={14} />} disabled={variables.length === 0} style={{ alignSelf: 'flex-start' }}
            onClick={() => setParams([...params, { field: '', op: 'in', param: variables[0] ?? '' }])} data-testid="keel-dashbuild-param-add">
            {variables.length === 0 ? t('dashbuild.filter.noVariables') : t('dashbuild.filter.addVariable')}
          </Button>
        </Stack>
      </Paper>
      {checked && invalid.size > 0 ? <Alert color="red" variant="light">{t('filter.incomplete')}</Alert> : null}
      <Group justify="flex-end" gap="xs">
        <Button variant="default" size="xs" onClick={onCancel}>{t('common.cancel')}</Button>
        <Button size="xs" onClick={save} data-testid="keel-dashbuild-filter-apply">{t('dashbuild.apply')}</Button>
      </Group>
    </Stack>
  )
}
