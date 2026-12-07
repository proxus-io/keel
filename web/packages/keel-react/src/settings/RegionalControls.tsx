import { Select, Stack, Text } from '@mantine/core'
import { currentFormatLocale, currentLocale, t } from '../i18n/i18n'
import { isValidLocaleTag } from '../i18n/locale'
import { browserTimeZone, offsetLabel, supportedTimeZones, zoneOffsetMinutes } from '../i18n/zone'
import { datePattern, timePattern } from '../editors/localeFormats'

/** Formatting locales offered on the settings page (any other valid BCP-47 tag stays selectable when it is the current value). */
export const COMMON_FORMAT_LOCALES = [
  'en-US', 'en-GB', 'en-CA', 'en-AU', 'en-IN', 'de-DE', 'de-AT', 'de-CH', 'fr-FR', 'fr-CA', 'fr-CH', 'it-IT', 'es-ES', 'es-MX', 'pt-PT',
  'pt-BR', 'nl-NL', 'sv-SE', 'da-DK', 'nb-NO', 'fi-FI', 'pl-PL', 'cs-CZ', 'ru-RU', 'uk-UA', 'tr-TR', 'ar-SA', 'he-IL', 'ja-JP', 'zh-CN',
  'ko-KR', 'hi-IN',
] as const

/** "(UTC+03:00) Europe/Istanbul" options, ordered by current offset then id. */
export const timeZoneOptions = (now: number = Date.now()): { value: string; label: string }[] =>
  supportedTimeZones()
    .map((zone) => {
      let offset = 0
      try {
        offset = zoneOffsetMinutes(now, zone)
      } catch {
        // a zone the engine lists but cannot format: shown as UTC
      }
      return { zone, offset }
    })
    .sort((a, b) => a.offset - b.offset || a.zone.localeCompare(b.zone))
    .map(({ zone, offset }) => ({ value: zone, label: `(${offsetLabel(offset)}) ${zone.replace(/_/g, ' ')}` }))

/** "Deutsch (Schweiz) · de-CH" in the UI language. */
export const formatLocaleLabel = (tag: string, uiLanguage: string = currentLocale()): string => {
  try {
    const name = new Intl.DisplayNames([uiLanguage], { type: 'language' }).of(tag)
    return name && name !== tag ? `${name} · ${tag}` : tag
  } catch {
    return tag
  }
}

const SAMPLE = Date.UTC(2026, 2, 15, 14, 30)

/** A date, a time and 1234567.89 in `tag` (the preview of the formats setting); patterns are those of the editors. */
export const formatPreview = (tag: string): { date: string; time: string; number: string; pattern: string } => {
  const date = new Intl.DateTimeFormat(tag, { dateStyle: 'medium', timeZone: 'UTC' }).format(SAMPLE)
  const time = new Intl.DateTimeFormat(tag, { timeStyle: 'short', timeZone: 'UTC' }).format(SAMPLE)
  const number = new Intl.NumberFormat(tag, { minimumFractionDigits: 2 }).format(1234567.89)
  return { date, time, number, pattern: `${datePattern(tag)} ${timePattern(tag)}` }
}

interface Props {
  label: string
  value: string | null
  onChange: (value: string | null) => void
  disabled?: boolean
  clearable?: boolean
  testId: string
}

/** Searchable IANA zone list with the current offsets (`time.zone`). */
export function TimeZoneControl({ label, value, onChange, disabled, clearable, testId }: Props) {
  const options = timeZoneOptions()
  const device = browserTimeZone()
  const data = value && !options.some((o) => o.value === value) ? [{ value, label: value }, ...options] : options
  return (
    <Select
      aria-label={label}
      size="xs"
      w={300}
      searchable
      value={value}
      onChange={(v) => onChange(v)}
      clearable={clearable}
      placeholder={clearable ? t('settings.notSet') : t('settings.zonePlaceholder')}
      description={value !== device ? t('zone.hint', { zone: value ?? '—', device }) : undefined}
      nothingFoundMessage={t('common.noMatches')}
      disabled={disabled}
      allowDeselect={false}
      limit={400}
      data={data}
      data-testid={testId}
    />
  )
}

/** Common formatting locales with a live preview of a date, a time and a number (`ui.formatLocale`). */
export function FormatLocaleControl({ label, value, onChange, disabled, clearable, testId }: Props) {
  const browser = globalThis.navigator?.language
  const tags = new Set<string>(COMMON_FORMAT_LOCALES)
  for (const extra of [value, isValidLocaleTag(browser) ? browser : null]) if (extra) tags.add(extra)
  const preview = formatPreview(value && isValidLocaleTag(value) ? value : currentFormatLocale())
  return (
    <Stack gap={2}>
      <Select
        aria-label={label}
        size="xs"
        w={300}
        searchable
        value={value}
        onChange={(v) => onChange(v)}
        clearable={clearable}
        placeholder={clearable ? t('settings.notSet') : t('settings.localePlaceholder')}
        nothingFoundMessage={t('common.noMatches')}
        disabled={disabled}
        allowDeselect={false}
        data={[...tags].map((tag) => ({ value: tag, label: formatLocaleLabel(tag) }))}
        data-testid={testId}
      />
      <Text fz="xs" c="dimmed" data-testid={`${testId}-preview`}>
        {t('settings.formatPreview', { date: preview.date, time: preview.time, number: preview.number })}
      </Text>
    </Stack>
  )
}
