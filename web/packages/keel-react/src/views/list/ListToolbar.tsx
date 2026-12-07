import { ActionIcon, Badge, Button, Checkbox, Group, Menu, Select, Text, TextInput, Title, Tooltip } from '@mantine/core'
import { IconChevronDown, IconChevronUp, IconColumns, IconLayoutRows, IconSearch, IconX } from '@tabler/icons-react'
import type { ReactNode } from 'react'
import type { EntityMeta } from '../../api/types'
import { AdvancedFilterButton, AdvancedFilterChip } from './filterBuilder/AdvancedFilter'
import { AiFilterInput } from './filterBuilder/AiFilterInput'
import type { FilterGroup } from './filterBuilder/filterTree'
import type { ListColumn } from '../../model'
import type { Density } from './GridTable'
import { t } from '../../i18n/i18n'
import { formatNumber } from '../../format'

export interface ListToolbarProps {
  entity: EntityMeta
  columns: readonly ListColumn[]
  loaded: number
  total: number | undefined
  hasMore: boolean
  search: string
  onSearch: ((value: string) => void) | null
  groupBy: string | null
  onGroupBy: (field: string | null) => void
  visibility: Record<string, boolean>
  onToggleColumn: (columnId: string, visible: boolean) => void
  /** Keyboard-accessible reordering in the column chooser (columns are in display order). */
  onMoveColumn?: (columnId: string, delta: -1 | 1) => void
  canMoveColumn?: (columnId: string, delta: -1 | 1) => boolean
  /** Resets widths, order, frozen columns and totals to the view's defaults. */
  onResetLayout?: () => void
  density: Density
  onDensity: (d: Density) => void
  activeFilters: number
  onClearFilters: () => void
  /** The advanced (AND / OR / NOT) filter: a toolbar button opening the builder and the applied filter as an editable chip. */
  advanced?: { value: FilterGroup | null; onChange: (next: FilterGroup | null) => void }
  /** Offer the natural-language "Ask" field (top-level lists; shown only when meta `ai.filter` is on). */
  aiFilter?: boolean
  actions: ReactNode
  slot: ReactNode
  /** Saved views menu (top-level lists). */
  variants?: ReactNode
  /** Object sets menu (top-level lists): apply a set, save the current filter as one. */
  objectSets?: ReactNode
  /** Export menu (top-level lists of exportable entities). */
  export?: ReactNode
  /** Import button (top-level lists of importable entities). */
  import?: ReactNode
  /** Bulk edit / delete of the selection (top-level lists of bulk-enabled entities). */
  bulk?: ReactNode
  /** Heading text and level (default: the entity caption as h1). */
  heading?: { text: string; order: 1 | 2 | 3 }
  /** Tree / list switch (tree entities). */
  tree?: ReactNode
}

export function ListToolbar(p: ListToolbarProps) {
  const groupable = p.columns.filter((c) => c.groupable)
  const countText =
    p.total === undefined
      ? t('list.loaded', { count: formatNumber(p.loaded, 'int64') })
      : p.hasMore || p.loaded < p.total
        ? t('list.loadedOf', { loaded: formatNumber(p.loaded, 'int64'), total: formatNumber(p.total, 'int64') })
        : p.total === 1
          ? t('list.rowCountOne')
          : t('list.rowsCount', { count: formatNumber(p.total, 'int64') })
  return (
    <Group justify="space-between" gap="xs" wrap="wrap" className="keel-list-toolbar">
      <Group gap="xs" wrap="nowrap">
        <Title order={p.heading?.order ?? 1} fz={p.heading && p.heading.order > 1 ? 'md' : 'lg'} fw={650}>
          {p.heading?.text ?? p.entity.caption}
        </Title>
        <Badge variant="light" color="gray" radius="sm" tt="none" data-testid="keel-row-count" aria-live="polite">
          {countText}
        </Badge>
        {p.activeFilters > 0 ? (
          <Button size="compact-xs" variant="subtle" color="gray" leftSection={<IconX size={12} />} onClick={p.onClearFilters}>
            {p.activeFilters === 1 ? t('list.clearFilter') : t('list.clearFilters', { count: p.activeFilters })}
          </Button>
        ) : null}
        {p.advanced ? <AdvancedFilterChip entity={p.entity} value={p.advanced.value} onChange={p.advanced.onChange} /> : null}
      </Group>
      <Group gap="xs" wrap="wrap">
        {p.bulk}
        {p.slot}
        {p.tree}
        {p.variants}
        {p.objectSets}
        {p.onSearch ? (
          <TextInput
            size="xs"
            w={200}
            placeholder={t('common.search')}
            aria-label={t('list.searchIn', { caption: p.heading?.text ?? p.entity.caption })}
            leftSection={<IconSearch size={14} />}
            value={p.search}
            onChange={(e) => p.onSearch?.(e.currentTarget.value)}
          />
        ) : null}
        {p.advanced && p.aiFilter ? <AiFilterInput entity={p.entity} value={p.advanced.value} onChange={p.advanced.onChange} /> : null}
        {p.advanced ? <AdvancedFilterButton entity={p.entity} value={p.advanced.value} onChange={p.advanced.onChange} /> : null}
        {groupable.length > 0 ? (
          <Select
            size="xs"
            w={170}
            placeholder={t('list.groupByEllipsis')}
            aria-label={t('list.groupBy')}
            clearable
            data={groupable.map((c) => ({ value: c.field, label: c.caption }))}
            value={p.groupBy}
            onChange={p.onGroupBy}
          />
        ) : null}
        <Menu closeOnItemClick={false} position="bottom-end" shadow="md">
          <Menu.Target>
            <Tooltip label={t('list.columns')}>
              <ActionIcon variant="default" size="md" aria-label={t('list.columns')}>
                <IconColumns size={16} />
              </ActionIcon>
            </Tooltip>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Label>{t('list.visibleColumns')}</Menu.Label>
            {p.columns.map((c) => (
              <Menu.Item key={c.id} component="div" className="keel-column-choice" data-column={c.id}>
                <Group gap={4} wrap="nowrap" justify="space-between">
                  <Checkbox
                    size="xs"
                    label={c.caption}
                    checked={p.visibility[c.id] !== false}
                    onChange={(e) => p.onToggleColumn(c.id, e.currentTarget.checked)}
                  />
                  {p.onMoveColumn ? (
                    <Group gap={0} wrap="nowrap">
                      {([-1, 1] as const).map((delta) => (
                        <ActionIcon
                          key={delta}
                          size="xs"
                          variant="subtle"
                          color="gray"
                          disabled={p.canMoveColumn ? !p.canMoveColumn(c.id, delta) : false}
                          aria-label={t(delta < 0 ? 'grid.moveUp' : 'grid.moveDown', { caption: c.caption })}
                          data-testid={delta < 0 ? 'keel-column-up' : 'keel-column-down'}
                          onClick={() => p.onMoveColumn?.(c.id, delta)}
                        >
                          {delta < 0 ? <IconChevronUp size={12} /> : <IconChevronDown size={12} />}
                        </ActionIcon>
                      ))}
                    </Group>
                  ) : null}
                </Group>
              </Menu.Item>
            ))}
            {p.onResetLayout ? (
              <>
                <Menu.Divider />
                <Menu.Item onClick={p.onResetLayout} data-testid="keel-reset-layout">
                  {t('grid.resetLayout')}
                </Menu.Item>
              </>
            ) : null}
          </Menu.Dropdown>
        </Menu>
        <Menu position="bottom-end" shadow="md">
          <Menu.Target>
            <Tooltip label={t('list.density')}>
              <ActionIcon variant="default" size="md" aria-label={t('list.density')}>
                <IconLayoutRows size={16} />
              </ActionIcon>
            </Tooltip>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Label>{t('list.rowDensity')}</Menu.Label>
            {(['compact', 'standard', 'comfortable'] as const).map((d) => (
              <Menu.Item key={d} onClick={() => p.onDensity(d)} rightSection={p.density === d ? <Text fz="xs">✓</Text> : null}>
                {t(d === 'compact' ? 'list.densityCompact' : d === 'standard' ? 'list.densityStandard' : 'list.densityComfortable')}
              </Menu.Item>
            ))}
          </Menu.Dropdown>
        </Menu>
        {p.import}
        {p.export}
        {p.actions}
      </Group>
    </Group>
  )
}
