import { ActionIcon, Badge, Box, Group, Paper, ScrollArea, Select, Stack, Tabs, TextInput, Tooltip } from '@mantine/core'
import { useElementSize } from '@mantine/hooks'
import { IconAlertTriangle, IconCopy, IconTrash, IconX } from '@tabler/icons-react'
import { currentLocale, t } from '../../../i18n/i18n'
import type { DashboardWidget } from '../../model/doc'
import { LinksEditor } from '../LinksEditor'
import { moveWidgetToSection, sectionOf, updateWidget } from '../model/docOps'
import { localText, setLocalText } from '../model/localText'
import { ObjectPicker } from '../pickers'
import type { Builder } from '../useBuilder'
import { variableNames } from '../VariablesEditor'
import { FieldDefaultsForm } from './FieldConfigTab'
import { OverridesTab } from './OverridesTab'
import { PanelPreview } from './PanelPreview'
import { QueryTab } from './QueryTab'
import { TransformTab } from './transform/TransformTab'
import { usePreviewResults } from './usePreviewResults'
import { VisualizationTab } from './VisualizationTab'

const mod = typeof navigator !== 'undefined' && /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘' : 'Ctrl+'

/** Editor of the selected widget: live preview, then Query / Transform / Visualization / Field / Overrides / Links tabs. */
export function PanelEditor({ builder, id, contextId, onContextId, firstIds }: {
  builder: Builder
  id: string
  contextId: string | null
  onContextId: (id: string | null) => void
  firstIds: Readonly<Record<string, string>>
}) {
  const doc = builder.doc
  const widget = doc.elements[id]
  // The preview's paper has a 1 px border inside this padded stack: same width, same request, one cached query.
  const { ref: bodyRef, width: bodyWidth } = useElementSize()
  const data = usePreviewResults({ doc, id, widget: widget ?? { type: 'markdown' }, width: Math.max(0, bodyWidth - 2), contextId, firstIds })
  if (!widget) return null
  const transformCount = widget.transformations?.length ?? 0
  const transformIssues = data.steps.filter((s, i) => s.issue && !widget.transformations?.[i]?.disabled).length
  const locale = currentLocale()
  const change = (w: DashboardWidget, group?: string) => builder.change(updateWidget(doc, id, w), group ? `${id}:${group}` : undefined)
  const section = sectionOf(doc, id)
  const variables = variableNames(doc)
  return (
    <Paper withBorder radius={0} className="keel-dashbuild-panel" data-testid="keel-dashbuild-panel" data-widget={id}
      style={{ width: 460, maxWidth: '100%', flexShrink: 0, borderTop: 0, borderBottom: 0, borderRight: 0, display: 'flex', flexDirection: 'column', minHeight: 0 }}>
      <Group gap={6} p="xs" wrap="nowrap" style={{ borderBottom: '1px solid var(--mantine-color-default-border)' }}>
        <TextInput size="xs" style={{ flex: 1 }} placeholder={t('dashbuild.panel.titlePlaceholder')} aria-label={t('dashbuild.panel.title')}
          value={localText(widget.title, locale)} onChange={(e) => change({ ...widget, title: setLocalText(widget.title, locale, e.currentTarget.value) || undefined }, 'title')}
          data-testid="keel-dashbuild-panel-title" />
        <Tooltip label={`${t('dashbuild.duplicate')} (${mod}D)`}>
          <ActionIcon variant="subtle" onClick={builder.duplicateSelected} aria-label={t('dashbuild.duplicate')} data-testid="keel-dashbuild-duplicate"><IconCopy size={16} /></ActionIcon>
        </Tooltip>
        <Tooltip label={`${t('dashbuild.remove')} (Del)`}>
          <ActionIcon variant="subtle" color="red" onClick={builder.removeSelected} aria-label={t('dashbuild.remove')} data-testid="keel-dashbuild-remove"><IconTrash size={16} /></ActionIcon>
        </Tooltip>
        <ActionIcon variant="subtle" onClick={() => builder.setSelected(null)} aria-label={t('common.close')}><IconX size={16} /></ActionIcon>
      </Group>
      <ScrollArea style={{ flex: 1 }} type="auto">
        <Stack gap="sm" p="xs" ref={bodyRef}>
          {doc.layout.sections.length > 1 && section ? (
            <Select size="xs" label={t('dashbuild.panel.section')} value={section.id} allowDeselect={false}
              data={doc.layout.sections.map((s, i) => ({ value: s.id, label: localText(s.title, locale) || t('dashbuild.sections.numbered', { n: i + 1 }) }))}
              onChange={(s) => s && builder.change(moveWidgetToSection(doc, id, s))} />
          ) : null}
          {doc.context ? (
            <ObjectPicker entityId={doc.context.entity} label={t('dashbuild.panel.previewObject')} value={contextId ? [contextId] : []}
              onChange={(ids) => onContextId(ids[0] ?? null)} />
          ) : null}
          <PanelPreview doc={doc} id={id} widget={widget} contextId={contextId} firstIds={firstIds} />
          <Tabs defaultValue={widget.queries?.length ? 'query' : 'viz'} keepMounted={false}>
            <Tabs.List grow>
              <Tabs.Tab value="query" data-testid="keel-dashbuild-tab-query">{t('dashbuild.panel.query')}</Tabs.Tab>
              <Tabs.Tab value="transform" data-testid="keel-dashbuild-transform-tab"
                rightSection={transformCount ? (
                  <Badge size="xs" circle={!transformIssues} variant={transformIssues ? 'light' : 'default'} color={transformIssues ? 'orange' : undefined}
                    leftSection={transformIssues ? <IconAlertTriangle size={10} aria-hidden /> : undefined}
                    aria-label={transformIssues ? t('dashbuild.transform.issues', { count: transformIssues }) : t('dashbuild.transform.badge', { count: transformCount })}
                    data-testid={transformIssues ? 'keel-dashbuild-transform-issues' : undefined}>
                    {transformCount}
                  </Badge>
                ) : undefined}>
                {t('dashbuild.panel.transform')}
              </Tabs.Tab>
              <Tabs.Tab value="viz" data-testid="keel-dashbuild-tab-viz">{t('dashbuild.panel.viz')}</Tabs.Tab>
              <Tabs.Tab value="field" data-testid="keel-dashbuild-tab-field">{t('dashbuild.panel.field')}</Tabs.Tab>
              <Tabs.Tab value="overrides">{t('dashbuild.panel.overrides')}</Tabs.Tab>
              <Tabs.Tab value="links">{t('dashbuild.panel.links')}</Tabs.Tab>
            </Tabs.List>
            <Box pt="sm">
              <Tabs.Panel value="query"><QueryTab widget={widget} onChange={change} variables={variables} results={data.raw} /></Tabs.Panel>
              <Tabs.Panel value="transform"><TransformTab widget={widget} onChange={change} input={data.input} steps={data.steps} /></Tabs.Panel>
              <Tabs.Panel value="viz"><VisualizationTab widget={widget} onChange={change} /></Tabs.Panel>
              <Tabs.Panel value="field">
                <FieldDefaultsForm value={widget.fieldConfig?.defaults ?? {}}
                  onChange={(defaults, group) => change({ ...widget, fieldConfig: { ...widget.fieldConfig, defaults: Object.keys(defaults).length ? defaults : undefined } }, group)} />
              </Tabs.Panel>
              <Tabs.Panel value="overrides"><OverridesTab widget={widget} onChange={change} /></Tabs.Panel>
              <Tabs.Panel value="links">
                <LinksEditor drilldown links={widget.links ?? []} onChange={(links) => change({ ...widget, links: links.length ? links : undefined }, 'links')} />
              </Tabs.Panel>
            </Box>
          </Tabs>
        </Stack>
      </ScrollArea>
    </Paper>
  )
}
