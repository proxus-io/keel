import { ActionIcon, Menu, Text } from '@mantine/core'
import { IconArrowLeft, IconArrowRight, IconDotsVertical, IconPin, IconPinnedOff, IconSum } from '@tabler/icons-react'
import type { AggregateFn } from '../../api/types'
import { t } from '../../i18n/i18n'
import type { MessageKey } from '../../i18n/messages.en'
import type { ListColumn } from '../../model'
import type { PinSide } from './gridLayout'

export const aggregateLabel = (fn: AggregateFn): string => t(`grid.fn.${fn}` as MessageKey)

export interface ColumnMenuProps {
  column: ListColumn
  pinned: PinSide | false
  canMoveLeft: boolean
  canMoveRight: boolean
  onPin: (side: PinSide | false) => void
  onMove: (delta: -1 | 1) => void
  /** Footer total of the column (undefined: none) and the aggregates it allows; absent when the grid has no footer support. */
  total?: AggregateFn
  allowedTotals?: readonly AggregateFn[]
  onTotal?: (fn: AggregateFn | undefined) => void
  onResetWidth: () => void
}

const check = (on: boolean) => (on ? <Text fz="xs">✓</Text> : null)

/** Header menu of a grid column: pin left / right, move (keyboard alternative to dragging), footer total and width reset. */
export function ColumnMenu(p: ColumnMenuProps) {
  const { onTotal, allowedTotals } = p
  return (
    <Menu position="bottom-end" shadow="md" withinPortal>
      <Menu.Target>
        <ActionIcon
          size="sm"
          variant="subtle"
          color="gray"
          className="keel-column-menu"
          aria-label={t('grid.columnMenu', { caption: p.column.caption })}
          data-testid="keel-column-menu"
        >
          <IconDotsVertical size={14} />
        </ActionIcon>
      </Menu.Target>
      <Menu.Dropdown data-testid="keel-column-menu-dropdown">
        <Menu.Item leftSection={<IconPin size={14} />} rightSection={check(p.pinned === 'start')} onClick={() => p.onPin('start')}
          data-testid="keel-pin-left">
          {t('grid.pinLeft')}
        </Menu.Item>
        <Menu.Item leftSection={<IconPin size={14} />} rightSection={check(p.pinned === 'end')} onClick={() => p.onPin('end')}
          data-testid="keel-pin-right">
          {t('grid.pinRight')}
        </Menu.Item>
        {p.pinned ? (
          <Menu.Item leftSection={<IconPinnedOff size={14} />} onClick={() => p.onPin(false)} data-testid="keel-unpin">
            {t('grid.unpin')}
          </Menu.Item>
        ) : null}
        <Menu.Divider />
        <Menu.Item leftSection={<IconArrowLeft size={14} />} disabled={!p.canMoveLeft} onClick={() => p.onMove(-1)} data-testid="keel-move-left">
          {t('grid.moveLeft')}
        </Menu.Item>
        <Menu.Item leftSection={<IconArrowRight size={14} />} disabled={!p.canMoveRight} onClick={() => p.onMove(1)} data-testid="keel-move-right">
          {t('grid.moveRight')}
        </Menu.Item>
        <Menu.Item onClick={p.onResetWidth}>{t('grid.resetWidth')}</Menu.Item>
        {onTotal && allowedTotals && allowedTotals.length > 0 ? (
          <>
            <Menu.Divider />
            <Menu.Label>
              <IconSum size={12} aria-hidden /> {t('grid.total')}
            </Menu.Label>
            <Menu.Item rightSection={check(!p.total)} onClick={() => onTotal(undefined)}>
              {t('grid.totalNone')}
            </Menu.Item>
            {allowedTotals.map((fn) => (
              <Menu.Item key={fn} rightSection={check(p.total === fn)} onClick={() => onTotal(fn)} data-testid={`keel-total-${fn}`}>
                {aggregateLabel(fn)}
              </Menu.Item>
            ))}
          </>
        ) : null}
      </Menu.Dropdown>
    </Menu>
  )
}
