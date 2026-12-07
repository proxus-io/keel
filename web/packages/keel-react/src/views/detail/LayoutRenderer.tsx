import { Box, Fieldset, Grid, Tabs, Text } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import type { Control, FieldErrors } from 'react-hook-form'
import { useMeta } from '../../api/hooks'
import { useKeel } from '../../context'
import type { KeelRegistry } from '../../registry/registry'
import type { EntityMeta, LayoutNodeMeta, MemberMeta, Row } from '../../api/types'
import { isEditable, layoutNodes, type FormMode } from '../../model'
import { collectionCount, entityCollections } from '../../schema/collections'
import type { FormValues } from '../../schema/formValues'
import { appearanceStyle, itemEffect, type AppearanceEffect, type AppearanceResult } from '../appearance'
import { restrictEffect } from '../../controllers/match'
import type { MemberState } from '../../controllers/types'
import { AggregatedGrid, type LinesFormValues } from './AggregatedGrid'
import { CollectionPanel } from './CollectionTabs'
import { MemberField } from './MemberField'
import type { AggregatedPart } from './useAggregated'
import { t } from '../../i18n/i18n'
import { formatNumber } from '../../format'

export interface LayoutRendererProps {
  entity: EntityMeta
  layout: LayoutNodeMeta
  mode: FormMode
  /** Members the form shows (readable; calculated only in edit mode), by id. */
  members: readonly MemberMeta[]
  control: Control<FormValues>
  linesControl: Control<LinesFormValues>
  /** The loaded object (edit mode) for $canWrite / $counts / $version. */
  object: Row | null
  /** Object passed to editors (references' display texts; prefilled in create mode). */
  fieldObject: Row | null
  /** Owner key (edit mode). */
  id?: string
  parts: readonly AggregatedPart[]
  aggregatedRows: Record<string, Row[]>
  ownerWritable: boolean
  lineErrors: Record<string, Record<number, string[]>>
  errors: FieldErrors
  appearance: AppearanceResult
  /** View controllers' member states (restrict only: hidden / read-only / required on top of appearance and permissions). */
  memberStates?: Readonly<Record<string, MemberState>>
  onConflict: () => void
}

const colSpan = (span: number | undefined, columns: number) => ({ base: 12, md: (12 / columns) * Math.min(span ?? 1, columns) })

/**
 * Renders a detail layout (meta detailView.layout): root / group / tab containers are grids of `columns`, children occupy `span`
 * cells; groups with a caption are fieldsets; tabs are Mantine tabs (a tab whose fields have errors shows a dot; a tab holding just
 * one collection shows its count). Items are member editors (Conditional Appearance applied: hidden, read-only, style);
 * collections are inline aggregated grids or nested lists (edit mode only); panels are registered components (KeelRegistry.registerPanel,
 * e.g. the History tab) shown for saved objects. Containers left empty are not rendered.
 */
export function LayoutRenderer(props: LayoutRendererProps) {
  const meta = useMeta()
  const { registry } = useKeel()
  const memberById = new Map(props.members.map((m) => [m.id, m]))
  const collections = new Map(entityCollections(props.entity, meta.data).map((c) => [c.collection.id, c]))
  const ctx: RenderContext = { ...props, memberById, collections, registry }
  return <Container node={props.layout} ctx={ctx} />
}

interface RenderContext extends LayoutRendererProps {
  memberById: Map<string, MemberMeta>
  collections: Map<string, ReturnType<typeof entityCollections>[number]>
  registry: KeelRegistry
}

/** Appearance effect of an item with the controllers' restrictions applied (they can hide / disable, never show / enable). */
const effectOf = (ctx: RenderContext, name: string): AppearanceEffect => restrictEffect(itemEffect(ctx.appearance, name), ctx.memberStates?.[name])

function memberOf(node: LayoutNodeMeta, ctx: RenderContext): MemberMeta | undefined {
  return node.member ? ctx.memberById.get(node.member) : undefined
}

/** Whether the node renders anything (items the form shows, collections available in this mode, containers with such content). */
function renders(node: LayoutNodeMeta, ctx: RenderContext): boolean {
  switch (node.type) {
    case 'item': {
      const m = memberOf(node, ctx)
      return !!m && effectOf(ctx, m.name).visible !== false
    }
    case 'collection': {
      const c = node.collection ? ctx.collections.get(node.collection) : undefined
      if (!c || effectOf(ctx, c.collection.name).visible === false) return false
      if (node.display === 'inline' || c.collection.kind === 'aggregated') return ctx.parts.some((p) => p.collection.id === c.collection.id)
      return ctx.mode === 'edit' && !!ctx.id && !!ctx.object
    }
    case 'space':
      return true
    case 'panel':
      // Panels (e.g. the audit history) describe a saved object: edit mode only, and only when a component is registered.
      return ctx.mode === 'edit' && !!ctx.id && !!ctx.object && !!node.panel && !!ctx.registry.panelFor(node.panel)
    default:
      return (node.children ?? []).some((c) => c.type !== 'space' && renders(c, ctx))
  }
}

function Container({ node, ctx }: { node: LayoutNodeMeta; ctx: RenderContext }) {
  const columns = Math.max(1, Math.min(node.columns ?? 1, 4))
  const children = (node.children ?? []).filter((c) => renders(c, ctx))
  return (
    <Grid gap="sm">
      {children.map((child) => (
        <Grid.Col key={child.id} span={colSpan(child.span, columns)}>
          <Node node={child} ctx={ctx} />
        </Grid.Col>
      ))}
    </Grid>
  )
}

function Node({ node, ctx }: { node: LayoutNodeMeta; ctx: RenderContext }): ReactNode {
  switch (node.type) {
    case 'group':
      return node.caption && node.showCaption !== false ? (
        <Fieldset legend={node.caption} variant="filled" radius="sm" p="sm" data-testid={`keel-group-${node.id.slice(6)}`}>
          <Container node={node} ctx={ctx} />
        </Fieldset>
      ) : (
        <Box data-testid={`keel-group-${node.id.slice(6)}`}>
          <Container node={node} ctx={ctx} />
        </Box>
      )
    case 'tabs':
      return <LayoutTabs node={node} ctx={ctx} />
    case 'item':
      return <Item node={node} ctx={ctx} />
    case 'collection':
      return <Collection node={node} ctx={ctx} />
    case 'panel': {
      const Panel = node.panel ? ctx.registry.panelFor(node.panel) : undefined
      return Panel && ctx.id && ctx.object ? (
        <Box data-testid={`keel-panel-${node.panel}`}>
          <Panel entity={ctx.entity} id={ctx.id} object={ctx.object} />
        </Box>
      ) : null
    }
    default:
      return null
  }
}

function Item({ node, ctx }: { node: LayoutNodeMeta; ctx: RenderContext }) {
  const base = memberOf(node, ctx)
  if (!base) return null
  const state = ctx.memberStates?.[base.name]
  const member = {
    ...base,
    ...(node.caption ? { caption: node.caption } : {}),
    ...(node.editorAlias ? { editorAlias: node.editorAlias } : {}),
    ...(state?.caption ? { caption: state.caption } : {}),
    ...(state?.required ? { required: true } : {}),
  }
  const effect = effectOf(ctx, base.name)
  const style = appearanceStyle(effect)
  const readOnly = !isEditable(ctx.entity, base, ctx.mode, ctx.object) || !!node.readOnly || effect.enabled === false
  return (
    <Box style={style} p={style?.backgroundColor ? 6 : undefined} className="keel-layout-item" data-member={base.name}
      data-appearance={style ? 'styled' : undefined} data-disabled={effect.enabled === false || undefined}>
      <MemberField entity={ctx.entity} member={member} control={ctx.control} readOnly={readOnly} object={ctx.fieldObject} />
    </Box>
  )
}

function Collection({ node, ctx }: { node: LayoutNodeMeta; ctx: RenderContext }) {
  const c = node.collection ? ctx.collections.get(node.collection) : undefined
  if (!c) return null
  const part = ctx.parts.find((p) => p.collection.id === c.collection.id)
  if (part && (node.display === 'inline' || c.collection.kind === 'aggregated')) {
    return (
      <AggregatedGrid owner={ctx.entity} part={part} control={ctx.linesControl} originals={ctx.aggregatedRows[part.collection.name] ?? []}
        readOnly={!ctx.ownerWritable || effectOf(ctx, c.collection.name).enabled === false}
        rowErrors={ctx.lineErrors[part.collection.name]} />
    )
  }
  if (ctx.mode !== 'edit' || !ctx.id || !ctx.object) return null
  return (
    <Box data-testid={`keel-collection-${c.collection.name}`}>
      <CollectionPanel owner={ctx.entity} id={ctx.id} object={ctx.object} collection={c.collection} element={c.element} onConflict={ctx.onConflict} />
    </Box>
  )
}

function LayoutTabs({ node, ctx }: { node: LayoutNodeMeta; ctx: RenderContext }) {
  const tabs = (node.children ?? []).filter((t) => t.type === 'tab' && renders(t, ctx))
  const [active, setActive] = useState<string | null>(null)
  if (tabs.length === 0) return null
  const current = tabs.some((t) => t.id === active) ? active! : tabs[0]!.id
  const hasCollections = tabs.some((t) => layoutNodes(t).some((n) => n.type === 'collection'))
  const errorNames = new Set(Object.keys(ctx.errors))
  const label = (tab: LayoutNodeMeta) => {
    const caption = tab.caption ?? tab.id.slice(4)
    const content = (tab.children ?? []).filter((c) => c.type !== 'space')
    if (content.length === 1 && content[0]!.type === 'collection' && ctx.object) {
      const c = content[0]!.collection ? ctx.collections.get(content[0]!.collection) : undefined
      const count = c ? collectionCount(ctx.object, c.collection.name) : undefined
      if (count !== undefined) return `${caption} (${formatNumber(count, 'int64')})`
    }
    return caption
  }
  return (
    <Box className="keel-layout-tabs" data-testid={hasCollections ? 'keel-collections' : `keel-tabs-${node.id.slice(5)}`}>
      <Tabs value={current} onChange={setActive} keepMounted={false}>
        <Tabs.List aria-label={node.caption ?? t('list.sections', { entity: ctx.entity.caption })}>
          {tabs.map((tab) => {
            const invalid = layoutNodes(tab).some((n) => n.type === 'item' && !!n.member && errorNames.has(ctx.memberById.get(n.member)?.name ?? ''))
            return (
              <Tabs.Tab key={tab.id} value={tab.id} data-testid={`keel-tab-${tab.id.slice(4)}`} data-invalid={invalid || undefined}
                rightSection={invalid ? <Text span c="red" fz="xs" aria-label={t('common.hasErrors')}>●</Text> : undefined}>
                {label(tab)}
              </Tabs.Tab>
            )
          })}
        </Tabs.List>
        {tabs.map((tab) => (
          <Tabs.Panel key={tab.id} value={tab.id} pt="sm">
            <Container node={tab} ctx={ctx} />
          </Tabs.Panel>
        ))}
      </Tabs>
    </Box>
  )
}
