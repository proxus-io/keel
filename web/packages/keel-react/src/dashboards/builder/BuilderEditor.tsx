import { Alert, Box, Button, Stack, Text, ThemeIcon } from '@mantine/core'
import { useMediaQuery } from '@mantine/hooks'
import { IconDeviceMobile, IconLayoutDashboard, IconPlus } from '@tabler/icons-react'
import { useState } from 'react'
import { currentLocale, t } from '../../i18n/i18n'
import { LeaveGuard } from '../../views/detail/LeaveGuard'
import { DashboardCanvas } from '../view/DashboardCanvas'
import { AddWidgetDialog, type WidgetPick } from './AddWidgetDialog'
import { ConflictDialog, DiscardDialog, DraftBanner, SaveMessageDialog } from './BuilderDialogs'
import { BuilderTopBar, type BuilderPanel } from './BuilderTopBar'
import { JsonDialog } from './JsonDialog'
import { addWidget, sectionOf, setSectionItems } from './model/docOps'
import { localText } from './model/localText'
import { defaultVariables } from './model/preview'
import { createWidget, ensureObjectVariable } from './model/queryFactory'
import { PanelEditor } from './panel/PanelEditor'
import { SectionsDrawer } from './SectionsDrawer'
import { SettingsDrawer } from './SettingsDrawer'
import { ShareDialog } from './ShareDialog'
import { useBuilder, type BuilderInit } from './useBuilder'
import { useBuilderKeys } from './useBuilderKeys'
import { useFirstObjects } from './useFirstObjects'
import { VariablesEditor } from './VariablesEditor'
import { VersionsDrawer } from './VersionsDrawer'

/** 24 column guides behind the grid while editing (items snap to these cells). */
const GUIDES = {
  backgroundImage: 'linear-gradient(to right, var(--mantine-color-default-border) 1px, transparent 1px)',
  backgroundSize: 'calc(100% / 24) 30px',
  backgroundPosition: '0 0',
} as const

/** Edit mode of a runtime dashboard: toolbar, the editable canvas, the selected widget's editor and the dialogs. */
export function BuilderEditor({ init }: { init: BuilderInit }) {
  const builder = useBuilder(init)
  const [panel, setPanel] = useState<BuilderPanel>(null)
  const [discarding, setDiscarding] = useState(false)
  const [contextId, setContextId] = useState<string | null>(null)
  const phone = useMediaQuery('(max-width: 48em)')
  const doc = builder.doc
  const firstIds = useFirstObjects(doc)
  const title = localText(doc.title, currentLocale()) || t('dashbuild.untitled')
  useBuilderKeys(builder, () => {
    if ((builder.dirty || !builder.id) && localText(doc.title, currentLocale()).trim()) void builder.save()
  })
  const close = () => setPanel(null)
  const pick = ({ entry, source, entity }: WidgetPick) => {
    let next = doc
    let param: string | undefined
    if (source === 'objectSeries' && entity) {
      const ensured = ensureObjectVariable(next, entity)
      next = ensured.doc
      param = ensured.name
    }
    const widget = createWidget(entry, source, entity, { objectParam: param })
    const section = builder.selected ? sectionOf(next, builder.selected)?.id : undefined
    const added = addWidget(next, widget, entry.defaultSize, section)
    builder.change(added.doc)
    builder.setSelected(added.id)
  }
  const empty = Object.keys(doc.elements).length === 0
  return (
    <Box style={{ display: 'flex', flexDirection: 'column', height: 'calc(100dvh - var(--app-shell-header-height, 0px))', minHeight: 420 }}
      data-testid="keel-dashbuild">
      <LeaveGuard entityCaption={title} isDirty={builder.isDirty} onSave={() => builder.save()} canSave dirty={builder.dirty} title={title} />
      <BuilderTopBar builder={builder} onOpen={setPanel} onDiscard={() => setDiscarding(true)} />
      {phone ? (
        <Alert color="yellow" variant="light" m="xs" mb={0} icon={<IconDeviceMobile size={16} />} data-testid="keel-dashbuild-phone">{t('dashbuild.phoneWarning')}</Alert>
      ) : null}
      <DraftBanner builder={builder} />
      <Box style={{ display: 'flex', flex: 1, minHeight: 0 }}>
        <Box style={{ flex: 1, minWidth: 0, overflow: 'auto' }} p="md" onClick={(e) => e.target === e.currentTarget && builder.setSelected(null)}>
          {empty ? (
            <Stack align="center" justify="center" gap="sm" py={80} data-testid="keel-dashbuild-empty">
              <ThemeIcon size={56} radius="xl" variant="light"><IconLayoutDashboard size={30} /></ThemeIcon>
              <Text fw={600}>{t('dashbuild.empty.title')}</Text>
              <Text fz="sm" c="dimmed" ta="center" maw={420}>{t('dashbuild.empty.hint')}</Text>
              <Button leftSection={<IconPlus size={16} />} onClick={() => setPanel('add')} data-testid="keel-dashbuild-empty-add">{t('dashbuild.addWidget')}</Button>
            </Stack>
          ) : (
            <Box style={GUIDES}>
              <DashboardCanvas
                doc={doc}
                editable
                selected={builder.selected}
                onSelect={(id) => builder.setSelected(id)}
                onLayoutChange={(sectionId, items) => builder.change(setSectionItems(doc, sectionId, items), `layout:${sectionId}`)}
                variables={defaultVariables(doc, firstIds)}
                context={doc.context && contextId ? { entity: doc.context.entity, id: contextId } : undefined}
              />
            </Box>
          )}
        </Box>
        {builder.selected ? <PanelEditor builder={builder} id={builder.selected} contextId={contextId} onContextId={setContextId} firstIds={firstIds} /> : null}
      </Box>
      <AddWidgetDialog opened={panel === 'add'} onClose={close} onPick={pick} />
      <JsonDialog opened={panel === 'json'} doc={doc} onApply={(next) => builder.change(next)} onClose={close} />
      <VersionsDrawer opened={panel === 'versions'} builder={builder} onClose={close} />
      <ShareDialog opened={panel === 'share'} value={builder.sharing} canShare={builder.canShare} onApply={builder.setSharing} onClose={close} />
      <SettingsDrawer opened={panel === 'settings'} doc={doc} onChange={builder.change} onClose={close} />
      <VariablesEditor opened={panel === 'variables'} doc={doc} onChange={builder.change} onClose={close} />
      <SectionsDrawer opened={panel === 'sections'} doc={doc} onChange={builder.change} onClose={close} />
      <SaveMessageDialog opened={panel === 'saveMessage'} builder={builder} onClose={close} />
      <DiscardDialog opened={discarding} onClose={() => setDiscarding(false)} onConfirm={builder.discard} />
      <ConflictDialog builder={builder} />
    </Box>
  )
}
