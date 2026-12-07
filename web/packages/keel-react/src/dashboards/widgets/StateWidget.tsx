// State lamps: one tile per object / series showing its current state (value mappings → text and color, thresholds for
// numbers), as a glowing lamp with the state text and the object's name; a grid for many objects.

import type { CSSProperties } from 'react'
import { frameLength, reduceValues, timeFieldOf, fieldLabel, type FrameValue, type OkResult, type ReduceCalc, seriesKey } from '../data/frames'
import { contrastText, themeColor, themeLightColor } from '../format/colors'
import { displayText, formatDisplay } from '../format/display'
import { fieldKeyOf, localText, resolveFieldConfig } from '../format/fieldConfig'
import type { WidgetRenderProps } from '../registry'
import { tileGrid } from './StatWidget'
import { optionsOf } from './widgetOptions'

export interface StateItem {
  key: string
  name: string
  value: FrameValue
  ref: string
  field: OkResult['frame']['fields'][number]
}

/** Current states: time frames → the last (or reduced) value of each field; row frames → one item per row and value field. */
export const stateItems = (results: readonly OkResult[], reduce: ReduceCalc): StateItem[] => {
  const out: StateItem[] = []
  for (const r of results) {
    const time = timeFieldOf(r.frame)
    if (time) {
      for (const f of r.frame.fields) {
        if (f === time) continue
        let value: FrameValue = null
        if (f.type === 'number') value = reduceValues(f.values as (number | null)[], reduce)
        else for (let i = f.values.length - 1; i >= 0 && value === null; i--) value = (f.values[i] ?? null) as FrameValue
        out.push({ key: seriesKey(r.ref, f), name: fieldLabel(f), value, ref: r.ref, field: f })
      }
      continue
    }
    const nameField = r.frame.fields.find((f) => f.type === 'string')
    const valueFields = r.frame.fields.filter((f) => f !== nameField && f.type !== 'id' && f.type !== 'time')
    const fields = valueFields.length > 0 ? valueFields : nameField ? [nameField] : []
    const labelField = valueFields.length > 0 ? nameField : r.frame.fields.find((f) => f.type === 'id')
    const n = frameLength(r.frame)
    for (let i = 0; i < n; i++) {
      for (const f of fields) {
        const name = labelField ? String(labelField.values[i] ?? '') : fieldLabel(f)
        out.push({ key: `${r.ref}/${f.name}/${i}`, name: fields.length > 1 ? `${name} · ${fieldLabel(f)}` : name, value: (f.values[i] ?? null) as FrameValue, ref: r.ref, field: f })
      }
    }
  }
  return out
}

export function StateBody({ widget, ok, width, height }: WidgetRenderProps & { ok: OkResult[] }) {
  const o = optionsOf('state', widget)
  const items = stateItems(ok, o.reduce).slice(0, 200)
  const auto = tileGrid(items.length, width, height)
  const cols = o.columns > 0 ? o.columns : auto.cols
  const rows = Math.ceil(items.length / cols)
  const tileH = (height - (rows - 1) * 8) / Math.max(1, rows)
  const tileW = (width - (cols - 1) * 8) / cols
  const compact = tileH < 64 || tileW < 110
  const title = localText(widget.title)
  return (
    <div className="keel-dash-state-grid" data-compact={compact || undefined} style={{ gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))` }}
      data-testid="keel-dash-state-grid">
      {items.map((item) => {
        const config = resolveFieldConfig(widget.fieldConfig, fieldKeyOf(item.ref, item.field), item.field)
        const shown = formatDisplay(item.value, config)
        const token = shown.token
        const showName = o.textMode === 'valueAndName' && (items.length > 1 || !title)
        return (
          <div key={item.key} className="keel-dash-lamp" data-state={token ?? 'none'} data-testid="keel-dash-lamp" role="status"
            aria-label={`${item.name}: ${displayText(shown)}`}
            style={token ? ({ '--lamp-color': themeColor(token), '--lamp-bg': themeLightColor(token), '--lamp-contrast': contrastText(token) } as CSSProperties) : undefined}>
            <span className="keel-dash-lamp-dot" aria-hidden />
            <span className="keel-dash-lamp-text">
              <span className="keel-dash-lamp-value" style={{ fontSize: Math.max(12, Math.min(28, tileH * 0.24, tileW / Math.max(4, displayText(shown).length * 0.62))) }}>
                {displayText(shown)}
              </span>
              {showName ? <span className="keel-dash-lamp-name">{item.name}</span> : null}
            </span>
          </div>
        )
      })}
    </div>
  )
}
