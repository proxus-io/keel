import { ActionIcon, Autocomplete, Badge, Button, Group, Paper, Stack, Text, TextInput, Tooltip } from '@mantine/core'
import { IconEye, IconEyeOff, IconMathFunction, IconTrash } from '@tabler/icons-react'
import { useMeta } from '../../../api/hooks'
import { currentLocale, t } from '../../../i18n/i18n'
import type { ExpressionQuery, WidgetQuery } from '../../model/doc'
import type { QueryResult } from '../../model/wire'
import { fieldChoices } from '../../transform'
import { expressionContext, querySummary, visibleOperands } from '../model/expressions'
import { localText, setLocalText } from '../model/localText'
import { ExpressionInput } from './ExpressionInput'
import { unitData } from './FieldConfigTab'
import { safely } from './usePreviewResults'

/** An expression query card: the expression with autocomplete over the other queries, display name, unit, and "show only the result". */
export function ExpressionQueryEditor({ query, queries, results, onChange, onRemove, onHideRefs }: {
  query: ExpressionQuery
  /** Every query of the widget (refs, summaries, cycle check). */
  queries: readonly WidgetQuery[]
  /** Raw results of the server queries ($A. field completion). */
  results?: readonly QueryResult[]
  onChange: (q: WidgetQuery) => void
  onRemove: () => void
  onHideRefs: (refs: string[]) => void
}) {
  const meta = useMeta().data
  const locale = currentLocale()
  const others = queries.filter((q) => q.ref !== query.ref)
  const refs = others.map((q) => ({ ref: q.ref, summary: querySummary(q, meta) }))
  const refFields: Record<string, { value: string; label: string }[]> = {}
  for (const q of others) refFields[q.ref] = safely(() => fieldChoices((results ?? []).filter((r) => r.ref === q.ref)), [])
  const operands = visibleOperands(queries, query.expression, query.ref)
  return (
    <Paper withBorder radius="sm" p="xs" data-testid="keel-dashbuild-query" data-ref={query.ref} data-source="expression">
      <Stack gap="xs">
        <Group justify="space-between" wrap="nowrap">
          <Group gap={6} wrap="nowrap">
            <Badge variant="filled" radius="sm" size="lg">{query.ref}</Badge>
            <Badge variant="light" color="violet" radius="sm" leftSection={<IconMathFunction size={12} />} data-testid="keel-dashbuild-expression-badge">
              {t('dashbuild.expr.badge')}
            </Badge>
          </Group>
          <Group gap={2} wrap="nowrap">
            <Tooltip label={query.hidden ? t('dashbuild.query.show') : t('dashbuild.query.hide')}>
              <ActionIcon variant="subtle" onClick={() => onChange({ ...query, hidden: query.hidden ? undefined : true })} aria-label={t('dashbuild.query.hide')}
                aria-pressed={!!query.hidden} data-testid="keel-dashbuild-query-hide">
                {query.hidden ? <IconEyeOff size={14} /> : <IconEye size={14} />}
              </ActionIcon>
            </Tooltip>
            <ActionIcon variant="subtle" color="red" onClick={onRemove} aria-label={t('dashbuild.remove')}><IconTrash size={14} /></ActionIcon>
          </Group>
        </Group>
        <ExpressionInput value={query.expression} onChange={(expression) => onChange({ ...query, expression })} multiline
          context={expressionContext(queries, query.ref)} refs={refs} refFields={refFields}
          label={t('dashbuild.expr.expression')} placeholder={others[0] ? `$${others[0].ref} * 100` : '$A * 100'} />
        <Text fz="xs" c="dimmed">{t('dashbuild.expr.hint')}</Text>
        {operands.length ? (
          <Group gap={6} wrap="nowrap" justify="space-between">
            <Text fz="xs" c="dimmed">{t('dashbuild.expr.operandsShown', { refs: operands.map((r) => `$${r}`).join(', ') })}</Text>
            <Button size="compact-xs" variant="light" leftSection={<IconEyeOff size={12} />} onClick={() => onHideRefs(operands)}
              data-testid="keel-dashbuild-expression-only-result">
              {t('dashbuild.expr.onlyResult')}
            </Button>
          </Group>
        ) : null}
        <Group grow gap="xs">
          <TextInput size="xs" label={t('dashbuild.expr.name')} placeholder={query.ref} value={localText(query.name, locale)}
            onChange={(e) => onChange({ ...query, name: setLocalText(query.name, locale, e.currentTarget.value) || undefined })} data-testid="keel-dashbuild-expression-name" />
          <Autocomplete size="xs" label={t('dashbuild.field.unit')} data={unitData()} value={query.unit ?? ''}
            onChange={(unit) => onChange({ ...query, unit: unit || undefined })} data-testid="keel-dashbuild-expression-unit" />
        </Group>
      </Stack>
    </Paper>
  )
}
