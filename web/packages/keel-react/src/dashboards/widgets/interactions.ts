// Clicks on categories, slices and rows: drill-down link (first widget link, templated) or cross-filter (default for bar / pie /
// table over an entity member). Nothing happens while editing.

import { useDashboardRuntime } from '../data/runtime'
import type { FrameValue } from '../data/frames'
import { rawValueOf } from '../data/enumCaptions'
import type { FrameField } from '../model/wire'
import type { WidgetRenderProps } from '../registry'
import { interpolate, linkSearch, linkTarget, useDashNavigate } from './links'

export interface ClickInfo {
  value: FrameValue
  /** Object id of the row / category (drill-down `${__id}`). */
  id?: FrameValue
  field?: FrameField
  /** Epoch ms (time series). */
  time?: number
}

/** The click handler of a widget's categories / rows; undefined when a click does nothing. */
export const useWidgetClick = (props: Pick<WidgetRenderProps, 'widget' | 'editing' | 'onCrossFilter'>): ((info: ClickInfo) => void) | undefined => {
  const runtime = useDashboardRuntime()
  const navigate = useDashNavigate()
  const { widget, editing, onCrossFilter } = props
  if (editing) return undefined
  const link = widget.links?.[0]
  if (link) {
    return (info) => {
      const values: Record<string, string | string[]> = { ...runtime.variables }
      const value = rawValueOf(info.field, info.value)
      values.__value = value === null ? '' : String(value)
      if (info.id !== undefined && info.id !== null) values.__id = String(info.id)
      if (info.field?.entity) values.__entity = info.field.entity
      if (info.time !== undefined) values.__time = new Date(info.time).toISOString()
      const target = linkTarget(interpolate(link.target, values, true), linkSearch(link, runtime.time, runtime.variables))
      if (target) navigate(target)
    }
  }
  if (widget.crossFilter === false || !onCrossFilter) return undefined
  return (info) => {
    const f = info.field
    if (!f?.entity || !f.member || info.value === undefined) return
    const value = rawValueOf(f, info.value)
    const same = runtime.crossFilter && runtime.crossFilter.entity === f.entity && runtime.crossFilter.field === f.member && runtime.crossFilter.value === value
    onCrossFilter(same ? null : { entity: f.entity, field: f.member, value })
  }
}
