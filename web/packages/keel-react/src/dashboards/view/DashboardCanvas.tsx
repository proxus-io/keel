// Renders a dashboard's sections on the 24-column grid (react-grid-layout v2, 30 px rows). Below 768 px widgets stack in one
// column ordered by y, x. Sections with a title collapse (collapsed sections never query). With `editable` the grid allows drag
// (header handle) and resize and reports layout changes; `selected` highlights a widget. The builder uses this same component.

import { UnstyledButton } from '@mantine/core'
import { IconChevronDown } from '@tabler/icons-react'
import { useState } from 'react'
import { GridLayout } from 'react-grid-layout'
import { registerBuiltinWidgets } from '../widgets'
import { localText } from '../format/fieldConfig'
import type { DashboardDoc, DashboardSection, GridItem } from '../model/doc'
import { DashboardRuntimeContext, type DashboardRuntime } from '../data/runtime'
import type { CrossFilter } from '../data/requests'
import { t } from '../../i18n/i18n'
import { fromRglLayout, GRID_COLUMNS, layoutChanged, ROW_HEIGHT, sectionOpen, STACK_BELOW, stackedHeight, stackedOrder, toRglLayout } from './layout'
import { useElementSize } from './useElementSize'
import { WidgetFrame } from './WidgetFrame'

export interface DashboardCanvasProps {
  doc: DashboardDoc
  /** Widgets the viewer cannot read (DashboardRecord.hiddenElements). */
  hiddenElements?: string[]
  variables?: Record<string, string[]>
  context?: { entity: string; id: string }
  /** Time override (picker state); defaults to doc.time. */
  time?: { from: string; to?: string; zone?: string }
  editable?: boolean
  selected?: string | null
  onSelect?: (elementId: string) => void
  onLayoutChange?: (sectionId: string, items: GridItem[]) => void
  kiosk?: boolean
  /** Auto refresh in seconds (default doc.time.refresh; 0 = off). */
  refresh?: number
  /** Active cross-filter (controlled); with onCrossFilter, bar / pie / table clicks set it. */
  crossFilter?: CrossFilter | null
  onCrossFilter?: (filter: CrossFilter | null) => void
  /** Brush-to-zoom on time series (absolute ISO range); omitted = zoom disabled. */
  onTimeChange?: (range: { from: string; to: string }) => void
}

registerBuiltinWidgets()

const MARGIN = 12
const KIOSK_MARGIN = 10

function Section({ section, doc, hidden, editable, selected, onSelect, onLayoutChange, width, margin, stacked }: {
  section: DashboardSection
  doc: DashboardDoc
  hidden: ReadonlySet<string>
  editable: boolean
  selected?: string | null
  onSelect?: (id: string) => void
  onLayoutChange?: (sectionId: string, items: GridItem[]) => void
  width: number
  margin: number
  stacked: boolean
}) {
  const items = section.items.filter((i) => doc.elements[i.element])
  if (stacked) {
    return (
      <div className="keel-dash-stack" style={{ gap: margin }} data-testid="keel-dash-stack">
        {stackedOrder(items).map((item) => (
          <div key={item.element} style={{ height: stackedHeight(item) }}>
            <WidgetFrame id={item.element} widget={doc.elements[item.element]!} hidden={hidden.has(item.element)} />
          </div>
        ))}
      </div>
    )
  }
  const layout = toRglLayout(items)
  return (
    <GridLayout
      width={width}
      layout={layout}
      gridConfig={{ cols: GRID_COLUMNS, rowHeight: ROW_HEIGHT, margin: [margin, margin], containerPadding: [0, 0] }}
      dragConfig={{ enabled: editable, handle: '.keel-dash-drag', threshold: 4 }}
      resizeConfig={{ enabled: editable, handles: ['se'] }}
      className="keel-dash-grid"
      onLayoutChange={(next) => {
        if (!editable || !onLayoutChange) return
        const updated = fromRglLayout(next)
        if (layoutChanged(items, updated)) onLayoutChange(section.id, updated)
      }}
    >
      {items.map((item) => (
        <div key={item.element}>
          <WidgetFrame id={item.element} widget={doc.elements[item.element]!} hidden={hidden.has(item.element)} editable={editable}
            selected={selected === item.element} onSelect={onSelect} />
        </div>
      ))}
    </GridLayout>
  )
}

export function DashboardCanvas(props: DashboardCanvasProps) {
  const { doc, editable = false, kiosk = false } = props
  const size = useElementSize<HTMLDivElement>()
  const [toggled, setToggled] = useState<ReadonlySet<string>>(() => new Set())
  const hidden = new Set(props.hiddenElements ?? [])
  const time = props.time ?? doc.time
  const runtime: DashboardRuntime = {
    time: { from: time.from, ...(time.to ? { to: time.to } : {}), ...(time.zone ? { zone: time.zone } : {}) },
    variables: props.variables ?? {},
    ...(props.context ? { context: props.context } : {}),
    refresh: props.refresh ?? doc.time.refresh ?? 0,
    crossFilter: props.crossFilter ?? null,
    setCrossFilter: props.onCrossFilter,
    setTime: props.onTimeChange,
    editing: editable,
    kiosk,
  }
  const stacked = size.width > 0 && size.width < STACK_BELOW && !editable
  const margin = kiosk ? KIOSK_MARGIN : MARGIN
  const toggle = (id: string) => setToggled((s) => {
    const next = new Set(s)
    if (next.has(id)) next.delete(id)
    else next.add(id)
    return next
  })
  const empty = doc.layout.sections.every((s) => s.items.length === 0)
  return (
    <DashboardRuntimeContext value={runtime}>
      <div ref={size.ref} className="keel-dash-canvas" data-kiosk={kiosk || undefined} data-editable={editable || undefined} data-testid="keel-dash-canvas">
        {empty ? <div className="keel-dash-empty-canvas">{t('dashview.emptyDashboard')}</div> : null}
        {size.width > 0 ? doc.layout.sections.map((section, index) => {
          const title = localText(section.title)
          const open = sectionOpen(section, toggled)
          return (
            <section key={section.id} className="keel-dash-section" data-section={section.id} aria-label={title || undefined}>
              {title ? (
                <UnstyledButton className="keel-dash-section-header" onClick={() => toggle(section.id)} aria-expanded={open}
                  data-testid="keel-dash-section-toggle" data-first={index === 0 || undefined}>
                  <IconChevronDown size={16} className="keel-dash-section-chevron" data-open={open || undefined} aria-hidden />
                  <span>{title}</span>
                  {!open ? <span className="keel-dash-section-count">{t('dashview.section.count', { count: section.items.length })}</span> : null}
                </UnstyledButton>
              ) : null}
              {open ? (
                <Section section={section} doc={doc} hidden={hidden} editable={editable} selected={props.selected} onSelect={props.onSelect}
                  onLayoutChange={props.onLayoutChange} width={size.width} margin={margin} stacked={stacked} />
              ) : null}
            </section>
          )
        }) : null}
      </div>
    </DashboardRuntimeContext>
  )
}
