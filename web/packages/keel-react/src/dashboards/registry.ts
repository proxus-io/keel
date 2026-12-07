// Widget registry of runtime dashboards: built-in widgets register at import (dashboards/widgets/index.ts), hosts and plugins
// may add or replace kinds with registerWidget. The viewer renders and the builder previews through getWidget.

import type { ComponentType } from 'react'
import type { DashboardWidget, WidgetType } from './model/doc'
import type { QueryResult } from './model/wire'

export interface WidgetRenderProps {
  id: string
  widget: DashboardWidget
  /** Results of the widget's queries (same order as widget.queries); undefined while loading. */
  results: QueryResult[] | undefined
  /** Resolved dashboard time (absolute) and zone. */
  time: { from: string; to: string; zone: string }
  width: number
  height: number
  /** True inside the builder (preview): no drill-down navigation. */
  editing?: boolean
  onCrossFilter?: (filter: { entity: string; field: string; value: unknown } | null) => void
  onTimeChange?: (range: { from: string; to: string }) => void
}

export interface WidgetDefinition {
  type: WidgetType | string
  /** Translation key of the picker caption. */
  label: string
  icon?: ComponentType<{ size?: number }>
  /** Default size in grid units (24 columns, 30 px rows). */
  defaultSize: { w: number; h: number }
  /** Query sources the widget can show (builder: data-first suggestions). */
  sources: ('entity' | 'telemetry' | 'latest' | 'objectSeries' | 'alarms' | 'none')[]
  /** New widget template. */
  create: () => DashboardWidget
  Component: ComponentType<WidgetRenderProps>
  /** Options editor of the builder's panel editor (optional; generic JSON editor otherwise). */
  OptionsEditor?: ComponentType<{ widget: DashboardWidget; onChange: (w: DashboardWidget) => void }>
}

const widgets = new Map<string, WidgetDefinition>()

export function registerWidget(definition: WidgetDefinition): void {
  widgets.set(definition.type, definition)
}

export function getWidget(type: string): WidgetDefinition | undefined {
  return widgets.get(type)
}

export function listWidgets(): WidgetDefinition[] {
  return [...widgets.values()]
}
