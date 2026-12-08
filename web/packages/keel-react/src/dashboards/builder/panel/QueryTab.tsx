import { Button, Group, Select, Stack, Switch, Text, Tooltip } from '@mantine/core'
import { IconMathFunction, IconPlus } from '@tabler/icons-react'
import { useMeta } from '../../../api/hooks'
import { t } from '../../../i18n/i18n'
import type { DashboardWidget, WidgetQuery } from '../../model/doc'
import type { QueryResult } from '../../model/wire'
import type { PickerSource } from '../model/catalog'
import { hideRefs, newExpressionQuery } from '../model/expressions'
import { defaultQuery, entitiesFor, hasAlarms } from '../model/queryFactory'
import { nextRef } from '../model/queryModel'
import { rangeOptions } from '../timeTokens'
import { QueryEditor } from './QueryEditor'

/** Queries A, B, C... of the widget (server queries and expressions over them) and its own time range (overrides the dashboard time). */
export function QueryTab({ widget, onChange, variables, results }: {
  widget: DashboardWidget
  onChange: (w: DashboardWidget, group?: string) => void
  variables: readonly string[]
  /** Raw preview results of the server queries (expression field completion). */
  results?: readonly QueryResult[]
}) {
  const meta = useMeta().data
  const queries = widget.queries ?? []
  const setQueries = (next: WidgetQuery[], group?: string) => onChange({ ...widget, queries: next.length ? next : undefined }, group)
  const add = () => {
    const last = queries.findLast((q) => q.source !== 'expression')
    const ref = nextRef(queries)
    if (last) return setQueries([...queries, { ...structuredClone(last), ref, hidden: undefined }])
    const source: PickerSource = (['telemetry', 'objectSeries', 'entity'] as const).find((s) => entitiesFor(meta, s).length > 0) ?? (hasAlarms(meta) ? 'alarms' : 'entity')
    const query = defaultQuery(source, widget.type, entitiesFor(meta, source)[0], { objectParam: variables[0] })
    if (query) setQueries([{ ...query, ref }])
  }
  const override = !!widget.time
  return (
    <Stack gap="sm">
      <Group gap="xs" align="flex-end" wrap="nowrap">
        <Switch size="xs" label={t('dashbuild.query.timeOverride')} checked={override}
          onChange={(e) => onChange({ ...widget, time: e.currentTarget.checked ? { from: 'now-1h', to: 'now' } : undefined })} mb={6} />
        {widget.time ? (
          <Select size="xs" style={{ flex: 1 }} data={rangeOptions()} value={widget.time.from} searchable aria-label={t('dashbuild.settings.from')}
            onChange={(from) => from && onChange({ ...widget, time: { ...widget.time, from } })} />
        ) : null}
      </Group>
      {queries.length === 0 ? <Text fz="sm" c="dimmed">{t('dashbuild.query.none')}</Text> : null}
      {queries.map((q, i) => (
        <QueryEditor key={q.ref} query={q} widgetType={widget.type} variables={variables} queries={queries} results={results}
          onChange={(next) => setQueries(queries.map((x, j) => (j === i ? next : x)), `query.${q.ref}`)}
          onRemove={() => setQueries(queries.filter((_, j) => j !== i))}
          onHideRefs={(refs) => setQueries(hideRefs(queries, refs))} />
      ))}
      <Group gap="xs">
        <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} onClick={add} data-testid="keel-dashbuild-query-add">
          {t('dashbuild.query.add')}
        </Button>
        <Tooltip label={t('dashbuild.expr.addHint')} multiline w={260} disabled={queries.length === 0}>
          <Button size="xs" variant="light" color="violet" leftSection={<IconMathFunction size={14} />} disabled={queries.length === 0}
            onClick={() => setQueries([...queries, newExpressionQuery(queries)])} data-testid="keel-dashbuild-add-expression">
            {t('dashbuild.expr.add')}
          </Button>
        </Tooltip>
      </Group>
    </Stack>
  )
}
