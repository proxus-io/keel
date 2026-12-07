import { ActionIcon, Badge, Box, Group, Menu, ScrollArea, Text, Tooltip, UnstyledButton } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { IconActivity, IconChevronDown, IconFileText, IconLayoutList, IconPlus, IconTable, IconX } from '@tabler/icons-react'
import { useState, type MouseEvent } from 'react'
import { useMeta } from '../../api/hooks'
import { t } from '../../i18n/i18n'
import { findEntity } from '../../model'
import type { ViewTab } from './tabsModel'

export interface TabStripProps {
  tabs: ViewTab[]
  active: string | null
  onActivate: (tab: ViewTab) => void
  /** Closes tabs (tabs with unsaved changes are confirmed first). */
  onClose: (keys: string[]) => void
}

/** The caption of a tab: the object's display value (forms), else the entity's caption (lists, new objects). */
export function useTabCaption(tab: ViewTab): string {
  const meta = useMeta()
  const entity = findEntity(meta.data, tab.entityId)
  const caption = entity?.caption ?? tab.entityId
  if (tab.kind === 'create') return t('common.newOf', { entity: caption })
  if (tab.kind === 'detail') return tab.caption ?? caption
  return caption
}

function TabIcon({ tab }: { tab: ViewTab }) {
  const meta = useMeta()
  if (tab.kind === 'create') return <IconPlus size={14} aria-hidden />
  if (tab.kind === 'detail') return <IconFileText size={14} aria-hidden />
  return findEntity(meta.data, tab.entityId)?.kind === 'telemetry' ? <IconActivity size={14} aria-hidden /> : <IconTable size={14} aria-hidden />
}

function TabLabel({ tab }: { tab: ViewTab }) {
  const caption = useTabCaption(tab)
  return (
    <Group gap={6} wrap="nowrap">
      <TabIcon tab={tab} />
      <Text fz="sm" truncate maw={180}>
        {caption}
      </Text>
      {tab.dirty ? <Box className="keel-tab-dirty" aria-label={t('tabs.unsaved')} role="img" /> : null}
    </Group>
  )
}

function TabButton({ tab, active, onActivate, onClose, others }: { tab: ViewTab; active: boolean; others: string[] } & Omit<TabStripProps, 'tabs' | 'active'>) {
  const [menu, setMenu] = useState(false)
  const caption = useTabCaption(tab)
  const onContextMenu = (e: MouseEvent) => {
    e.preventDefault()
    setMenu(true)
  }
  return (
    <Menu opened={menu} onChange={(o) => (o ? undefined : setMenu(false))} position="bottom-start" shadow="md" withinPortal>
      <Menu.Target>
        <Group
          gap={2}
          wrap="nowrap"
          className="keel-tab"
          data-active={active || undefined}
          data-dirty={tab.dirty || undefined}
          data-key={tab.key}
          data-testid="keel-tab"
          onContextMenu={onContextMenu}
          onMouseDown={(e) => {
            if (e.button === 1) e.preventDefault() // no autoscroll on middle click
          }}
          onAuxClick={(e) => {
            if (e.button === 1) onClose([tab.key])
          }}
        >
          <UnstyledButton role="tab" aria-selected={active} className="keel-tab-button" onClick={() => onActivate(tab)} title={caption}>
            <TabLabel tab={tab} />
          </UnstyledButton>
          <ActionIcon size="xs" variant="subtle" color="gray" aria-label={t('tabs.closeTab', { name: caption })} onClick={() => onClose([tab.key])} data-testid="keel-tab-close">
            <IconX size={12} />
          </ActionIcon>
        </Group>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Item onClick={() => onClose([tab.key])}>{t('tabs.close')}</Menu.Item>
        <Menu.Item onClick={() => onClose(others)} disabled={others.length === 0} data-testid="keel-tab-close-others">
          {t('tabs.closeOthers')}
        </Menu.Item>
        <Menu.Item onClick={() => onClose([tab.key, ...others])} data-testid="keel-tab-close-all">
          {t('tabs.closeAll')}
        </Menu.Item>
      </Menu.Dropdown>
    </Menu>
  )
}

function AllTabsMenu({ tabs, active, onActivate, onClose, compact }: TabStripProps & { compact: boolean }) {
  const current = tabs.find((tab) => tab.key === active)
  return (
    <Menu position="bottom-end" shadow="md" withinPortal width={280}>
      <Menu.Target>
        {compact ? (
          <UnstyledButton className="keel-tabs-compact" data-testid="keel-tabs-overflow" aria-label={t('tabs.all')}>
            <Group gap={6} wrap="nowrap">
              {current ? <TabLabel tab={current} /> : <Text fz="sm">{t('tabs.home')}</Text>}
              <Badge size="xs" variant="light" radius="sm">
                {tabs.length}
              </Badge>
              <IconChevronDown size={14} aria-hidden />
            </Group>
          </UnstyledButton>
        ) : (
          <Tooltip label={t('tabs.all')}>
            <ActionIcon variant="subtle" size="sm" aria-label={t('tabs.all')} data-testid="keel-tabs-overflow">
              <IconLayoutList size={14} />
            </ActionIcon>
          </Tooltip>
        )}
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Label>{t('tabs.all')}</Menu.Label>
        {tabs.map((tab) => (
          <Menu.Item key={tab.key} onClick={() => onActivate(tab)} fw={tab.key === active ? 650 : undefined} data-testid="keel-tabs-item">
            <TabLabel tab={tab} />
          </Menu.Item>
        ))}
        <Menu.Divider />
        {current ? <Menu.Item onClick={() => onClose([current.key])}>{t('tabs.close')}</Menu.Item> : null}
        <Menu.Item onClick={() => onClose(tabs.filter((tab) => tab.key !== active).map((tab) => tab.key))} disabled={tabs.length < 2}>
          {t('tabs.closeOthers')}
        </Menu.Item>
        <Menu.Item onClick={() => onClose(tabs.map((tab) => tab.key))}>{t('tabs.closeAll')}</Menu.Item>
        <Menu.Divider />
        <Text fz="xs" c="dimmed" px="sm" py={4}>
          {t('tabs.shortcuts')}
        </Text>
      </Menu.Dropdown>
    </Menu>
  )
}

/**
 * The tab strip of the tabbed shell: one tab per open view (icon by kind, caption, dirty dot, close button), a context menu (close,
 * close others, close all), middle-click to close and a menu of all open views. On narrow screens the strip collapses into that menu.
 */
export function TabStrip(props: TabStripProps) {
  const compact = useMediaQuery('(max-width: 48em)', false, { getInitialValueInEffect: false })
  if (props.tabs.length === 0) return null
  return (
    <Group className="keel-tabs" gap={4} wrap="nowrap" role="tablist" aria-label={t('tabs.strip')} data-testid="keel-tabs" data-compact={compact || undefined}>
      {compact ? (
        <AllTabsMenu {...props} compact />
      ) : (
        <>
          <ScrollArea type="hover" scrollbarSize={4} style={{ flex: 1 }} offsetScrollbars={false}>
            <Group gap={4} wrap="nowrap">
              {props.tabs.map((tab) => (
                <TabButton
                  key={tab.key}
                  tab={tab}
                  active={tab.key === props.active}
                  others={props.tabs.filter((o) => o.key !== tab.key).map((o) => o.key)}
                  onActivate={props.onActivate}
                  onClose={props.onClose}
                />
              ))}
            </Group>
          </ScrollArea>
          <AllTabsMenu {...props} compact={false} />
        </>
      )}
    </Group>
  )
}
