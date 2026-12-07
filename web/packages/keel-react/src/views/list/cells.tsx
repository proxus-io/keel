import { Anchor, Badge, Group, Progress, Text, type MantineColor } from '@mantine/core'
import { IconCheck, IconX } from '@tabler/icons-react'
import { Link } from '@tanstack/react-router'
import { formatNumber, formatValue, shortGuid } from '../../format'
import { t } from '../../i18n/i18n'
import type { CellComponent, CellProps } from '../../registry/registry'
import { paths } from '../../shell/paths'
import { UserName } from '../../users/UserName'
import { StateBadge } from '../common/StateMenu'

// Built-in list cell renderers (registered by createDefaultRegistry; apps replace or add their own with registerCell).

/** Booleans: a check for true, a cross for false, nothing for null. */
export function BooleanCell({ value }: CellProps) {
  if (value === null || value === undefined) return null
  return value ? (
    <IconCheck size={14} aria-label={t('grid.cellTrue')} className="keel-cell-bool" data-value="true" />
  ) : (
    <IconX size={14} aria-label={t('grid.cellFalse')} className="keel-cell-bool" data-value="false" />
  )
}

/**
 * Percent / progress (alias `progress` or `percent`): a bar from the member's range (`[Range]`, default 0..100) with the value as text.
 */
export function ProgressCell({ value, column }: CellProps) {
  if (typeof value !== 'number' || !Number.isFinite(value)) return null
  const min = column.member.rangeMin ?? 0
  const max = column.member.rangeMax ?? 100
  const percent = max > min ? Math.min(100, Math.max(0, ((value - min) / (max - min)) * 100)) : 0
  return (
    <Group gap={6} wrap="nowrap" className="keel-cell-progress">
      <Progress value={percent} size="sm" style={{ flex: 1 }} aria-hidden />
      <Text span fz="xs" className="keel-cell-progress-text">
        {formatNumber(value, column.dataType)}
        {max === 100 && min === 0 ? '%' : ''}
      </Text>
    </Group>
  )
}

/**
 * Enum badge with optional colors by enum name (or numeric value), e.g.
 * `registry.registerCell({ alias: 'priority' }, enumBadgeCell({ High: 'red', Low: 'gray' }))`. State members use their state colors.
 */
export const enumBadgeCell = (colors: Readonly<Record<string, MantineColor>> = {}): CellComponent =>
  function EnumBadge({ value, column, entity }: CellProps) {
    if (value === null || value === undefined) return null
    const machine = column.member.stateMachine && !column.isReferencePath
      ? entity?.stateMachines?.find((m) => m.id === column.member.stateMachine)
      : undefined
    if (machine) return <StateBadge machine={machine} value={value} size="sm" />
    const name = column.member.enumValues?.find((e) => e.value === value)?.name
    const color = (name !== undefined ? colors[name] : undefined) ?? colors[String(value)] ?? 'gray'
    return (
      <Badge size="sm" variant="light" color={color} radius="sm" tt="none" fw={500} className="keel-cell-badge" data-value={name ?? String(value)}>
        {formatValue(value, 'enum', column.member)}
      </Badge>
    )
  }

/** The default enum cell: a gray badge (state members: the state's color). */
export const EnumBadgeCell = enumBadgeCell()

/**
 * References: the display text (or short id) as a link to the referenced object's detail view, when the target is readable and
 * the row carries the key. A click on the link does not open the row.
 */
export function ReferenceCell({ value, column, row }: CellProps) {
  if (value === null || value === undefined) return null
  const target = column.member.reference
  const key = row?.[column.member.name]
  const text = column.isReferencePath ? formatValue(value, column.dataType, column.member) : shortGuid(String(value))
  if (!target || (typeof key !== 'string' && typeof key !== 'number')) return <>{text}</>
  return (
    <Anchor
      component={Link}
      to={paths.detail(target, String(key))}
      fz="inherit"
      className="keel-cell-link"
      aria-label={t('grid.openReference', { caption: text })}
      onClick={(e: { stopPropagation: () => void }) => e.stopPropagation()}
      onKeyDown={(e: { stopPropagation: () => void }) => e.stopPropagation()}
    >
      {text}
    </Anchor>
  )
}

/** `[UserReference]` members (alias `user`): the user's name instead of the id. */
export function UserCell({ value, column }: CellProps) {
  if (value === null || value === undefined) return null
  if (column.isReferencePath || typeof value !== 'string') return <>{formatValue(value, column.dataType, column.member)}</>
  return <UserName id={value} />
}
