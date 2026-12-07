// Field configuration of a widget: defaults, then the overrides that match a field (by query ref, field name or series key).

import { currentLocale } from '../../i18n/i18n'
import type { FieldConfig, FieldDefaults, LocalText, ValueMapping } from '../model/doc'
import type { FrameField } from '../model/wire'

/** Text of a LocalText in the UI locale: exact tag, its language, English, then the first one. */
export const localText = (text: LocalText | null | undefined, locale: string = currentLocale()): string => {
  if (text === null || text === undefined) return ''
  if (typeof text === 'string') return text
  const language = locale.split('-')[0] ?? locale
  return text[locale] ?? text[language] ?? text.en ?? Object.values(text)[0] ?? ''
}

/** What a field is matched against: the query ref, the field name (or member) and the series (split-by key / object id). */
export interface FieldKey {
  ref?: string
  field?: string
  series?: string
}

export const fieldKeyOf = (ref: string, field: Pick<FrameField, 'name' | 'member' | 'series'>): FieldKey => ({
  ref,
  field: field.name,
  series: field.series,
})

const matches = (match: FieldKey, key: FieldKey, member?: string): boolean =>
  (match.ref === undefined || match.ref === key.ref) &&
  (match.field === undefined || match.field === key.field || (member !== undefined && match.field === member)) &&
  (match.series === undefined || match.series === key.series)

const merge = (base: FieldDefaults, next: FieldDefaults): FieldDefaults => {
  const out: FieldDefaults = { ...base }
  for (const [k, v] of Object.entries(next)) if (v !== undefined) (out as Record<string, unknown>)[k] = v
  return out
}

/**
 * The effective config of one field: the frame's unit (when the widget sets none) < the widget defaults < matching overrides, in
 * declaration order (later wins).
 */
export const resolveFieldConfig = (config: FieldConfig | undefined, key: FieldKey, field?: Pick<FrameField, 'unit' | 'member'>): FieldDefaults => {
  let out: FieldDefaults = field?.unit ? { unit: field.unit } : {}
  if (config?.defaults) out = merge(out, config.defaults)
  for (const o of config?.overrides ?? []) if (matches(o.match, key, field?.member)) out = merge(out, o.set)
  return out
}

/** The step of `value` among ascending thresholds (the base step's value is null = −∞); null without thresholds. */
export const thresholdStep = (
  value: number | null | undefined,
  thresholds: FieldDefaults['thresholds'],
): { value: number | null; color: string } | null => {
  if (!thresholds || thresholds.length === 0) return null
  const steps = [...thresholds].sort((a, b) => (a.value ?? -Infinity) - (b.value ?? -Infinity))
  if (value === null || value === undefined || Number.isNaN(value)) return steps[0] ?? null
  let found = steps[0] ?? null
  for (const s of steps) if (s.value === null || value >= s.value) found = s
  return found
}

/** The value mapping that applies to `value` (first match wins): exact value (as text), or a numeric range (inclusive). */
export const findMapping = (value: unknown, mappings: readonly ValueMapping[] | undefined): ValueMapping | null => {
  if (!mappings || value === null || value === undefined) return null
  for (const m of mappings) {
    if (m.type === 'value') {
      if (String(value) === m.value || (typeof value === 'boolean' && m.value === (value ? 'true' : 'false'))) return m
    } else if (typeof value === 'number' && !Number.isNaN(value)) {
      if ((m.from === undefined || value >= m.from) && (m.to === undefined || value <= m.to)) return m
    }
  }
  return null
}
