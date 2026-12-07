import { ActionIcon, Badge, Button, Group, Menu, Paper, TextInput, Tooltip } from '@mantine/core'
import {
  IconAdjustments, IconArrowBackUp, IconArrowForwardUp, IconBraces, IconChevronDown, IconDots, IconEye, IconHistory, IconLayoutRows,
  IconPlus, IconShare, IconVariable,
} from '@tabler/icons-react'
import { Link } from '@tanstack/react-router'
import { currentLocale, t } from '../../i18n/i18n'
import { dashPaths } from './dashPaths'
import { localText, setLocalText } from './model/localText'
import type { Builder } from './useBuilder'

export type BuilderPanel = 'add' | 'json' | 'versions' | 'share' | 'settings' | 'variables' | 'sections' | 'saveMessage' | null

const mod = typeof navigator !== 'undefined' && /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘' : 'Ctrl+'

/** Edit-mode toolbar: inline title, undo / redo, add widget, sections, variables, settings, share, JSON / versions, discard, save. */
export function BuilderTopBar({ builder, onOpen, onDiscard }: { builder: Builder; onOpen: (panel: BuilderPanel) => void; onDiscard: () => void }) {
  const locale = currentLocale()
  const title = localText(builder.doc.title, locale)
  return (
    <Paper withBorder radius={0} px="md" py={6} className="keel-dashbuild-topbar" data-testid="keel-dashbuild-topbar"
      style={{ position: 'sticky', top: 0, zIndex: 20, borderLeft: 0, borderRight: 0, borderTop: 0 }}>
      <Group justify="space-between" wrap="nowrap" gap="sm">
        <Group gap="xs" wrap="nowrap" style={{ minWidth: 0, flex: 1 }}>
          <TextInput
            value={title}
            onChange={(e) => builder.change({ ...builder.doc, title: setLocalText(builder.doc.title, locale, e.currentTarget.value) }, 'title')}
            placeholder={t('dashbuild.titlePlaceholder')}
            aria-label={t('dashbuild.title')}
            variant="unstyled"
            fw={650}
            fz="lg"
            style={{ flex: 1, minWidth: 120 }}
            error={title.trim() === ''}
            data-testid="keel-dashbuild-title"
          />
          {builder.dirty ? <Badge variant="light" color="yellow" radius="sm" tt="none">{t('dashbuild.unsaved')}</Badge> : null}
        </Group>
        <Group gap={6} wrap="nowrap">
          <Tooltip label={`${t('dashbuild.undo')} (${mod}Z)`}>
            <ActionIcon variant="subtle" onClick={builder.undo} disabled={!builder.canUndo} aria-label={t('dashbuild.undo')} data-testid="keel-dashbuild-undo">
              <IconArrowBackUp size={18} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label={`${t('dashbuild.redo')} (${mod}⇧Z)`}>
            <ActionIcon variant="subtle" onClick={builder.redo} disabled={!builder.canRedo} aria-label={t('dashbuild.redo')} data-testid="keel-dashbuild-redo">
              <IconArrowForwardUp size={18} />
            </ActionIcon>
          </Tooltip>
          <Button size="xs" variant="light" leftSection={<IconPlus size={16} />} onClick={() => onOpen('add')} data-testid="keel-dashbuild-add">
            {t('dashbuild.addWidget')}
          </Button>
          <Tooltip label={t('dashbuild.sections')}>
            <ActionIcon variant="default" size="md" onClick={() => onOpen('sections')} aria-label={t('dashbuild.sections')} data-testid="keel-dashbuild-sections">
              <IconLayoutRows size={16} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label={t('dashbuild.variables')}>
            <ActionIcon variant="default" size="md" onClick={() => onOpen('variables')} aria-label={t('dashbuild.variables')} data-testid="keel-dashbuild-variables">
              <IconVariable size={16} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label={t('dashbuild.settings')}>
            <ActionIcon variant="default" size="md" onClick={() => onOpen('settings')} aria-label={t('dashbuild.settings')} data-testid="keel-dashbuild-settings">
              <IconAdjustments size={16} />
            </ActionIcon>
          </Tooltip>
          <Tooltip label={builder.canShare ? t('dashbuild.share') : t('dashbuild.share.notAllowed')}>
            <ActionIcon variant="default" size="md" onClick={() => onOpen('share')} aria-label={t('dashbuild.share')} data-testid="keel-dashbuild-share">
              <IconShare size={16} />
            </ActionIcon>
          </Tooltip>
          <Menu position="bottom-end" withinPortal>
            <Menu.Target>
              <ActionIcon variant="default" size="md" aria-label={t('dashbuild.more')} data-testid="keel-dashbuild-more">
                <IconDots size={16} />
              </ActionIcon>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Item leftSection={<IconBraces size={14} />} onClick={() => onOpen('json')} data-testid="keel-dashbuild-json">
                {t('dashbuild.json')}
              </Menu.Item>
              <Menu.Item leftSection={<IconHistory size={14} />} onClick={() => onOpen('versions')} disabled={!builder.id} data-testid="keel-dashbuild-versions">
                {t('dashbuild.versions')}
              </Menu.Item>
              {builder.id ? (
                <Menu.Item leftSection={<IconEye size={14} />} component={Link} to={dashPaths.view(builder.id)}>
                  {t('dashbuild.openViewer')}
                </Menu.Item>
              ) : null}
            </Menu.Dropdown>
          </Menu>
          <Button size="xs" variant="default" onClick={onDiscard} disabled={!builder.dirty} data-testid="keel-dashbuild-discard">
            {t('dashbuild.discard')}
          </Button>
          <Group gap={0} wrap="nowrap">
            <Button size="xs" onClick={() => void builder.save()} loading={builder.saving} disabled={title.trim() === '' || (!builder.dirty && !!builder.id)}
              style={{ borderTopRightRadius: 0, borderBottomRightRadius: 0 }} data-testid="keel-dashbuild-save">
              {t('common.save')}
            </Button>
            <Menu position="bottom-end" withinPortal>
              <Menu.Target>
                <ActionIcon size={30} variant="filled" aria-label={t('dashbuild.saveOptions')} disabled={title.trim() === '' || !builder.id}
                  style={{ borderTopLeftRadius: 0, borderBottomLeftRadius: 0, borderLeft: '1px solid rgba(255,255,255,0.3)' }}>
                  <IconChevronDown size={14} />
                </ActionIcon>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Item onClick={() => onOpen('saveMessage')} data-testid="keel-dashbuild-save-message">{t('dashbuild.saveWithMessage')}</Menu.Item>
              </Menu.Dropdown>
            </Menu>
          </Group>
        </Group>
      </Group>
    </Paper>
  )
}
