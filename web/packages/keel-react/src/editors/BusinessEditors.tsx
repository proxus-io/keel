import { Select } from '@mantine/core'
import { useCalendars } from '../api/calendarsApi'
import type { EditorProps } from '../registry/registry'
import { t } from '../i18n/i18n'
import { timeZoneOptions } from '../settings/RegionalControls'
import { editorInputProps } from './basic'

/**
 * `[TimeZone]` members (editor alias `timeZone`): a searchable IANA zone list with the current offsets ("(UTC+01:00) Europe/Berlin").
 * Empty = no zone of its own (the value is sent as ""; the server stores null and the parent's or organization's zone applies).
 */
export function TimeZoneEditor(p: EditorProps) {
  const value = typeof p.value === 'string' && p.value ? p.value : null
  const options = timeZoneOptions()
  // A stored zone the browser does not list (older tz data, a link name) stays visible.
  const data = value && !options.some((o) => o.value === value) ? [{ value, label: value }, ...options] : options
  return (
    <Select
      {...editorInputProps(p)}
      searchable
      clearable={!p.required && !p.readOnly}
      data={data}
      limit={400}
      value={value}
      placeholder={p.readOnly ? undefined : t('settings.zonePlaceholder')}
      nothingFoundMessage={t('common.noMatches')}
      onChange={(v) => p.onChange(v ?? '')}
      data-testid="keel-timezone-editor"
    />
  )
}

/**
 * `[WorkCalendar]` members (editor alias `workCalendar`): one of the tenant's calendars (`GET /api/calendars`) by name, clearable (the
 * organization's default calendar applies then). A name the list does not contain stays shown.
 */
export function WorkCalendarEditor(p: EditorProps) {
  const calendars = useCalendars()
  const value = typeof p.value === 'string' && p.value ? p.value : null
  const items = calendars.data?.items ?? []
  const data = items.map((c) => ({ value: c.name, label: c.caption && c.caption !== c.name ? `${c.caption} · ${c.name}` : c.name }))
  if (value && !items.some((c) => c.name === value)) data.unshift({ value, label: value })
  return (
    <Select
      {...editorInputProps(p)}
      searchable
      clearable={!p.required && !p.readOnly}
      data={data}
      value={value}
      placeholder={p.readOnly ? undefined : t('calendars.editorPlaceholder')}
      nothingFoundMessage={calendars.isLoading ? t('common.loadingEllipsis') : t('common.noMatches')}
      onChange={(v) => p.onChange(v ?? '')}
      data-testid="keel-workcalendar-editor"
    />
  )
}
