import { DateTimePicker, type DateTimePickerProps } from '@mantine/dates'
import { useState, type ReactNode } from 'react'
import { currentFormatLocale, currentTimeZone, t } from '../i18n/i18n'
import {
  effectiveZone, instantToPicker, instantToWall, parseWall, pickerToInstant, zoneDiffersFromBrowser, zoneShortName, type WallKind, type WallTime,
} from '../i18n/zone'
import { datePattern, timePattern } from './localeFormats'

const pad = (n: number, width = 2) => String(n).padStart(width, '0')

/**
 * A dayjs-style pattern (YYYY MM DD HH hh mm ss A) applied to wall-time fields directly: never through a browser-local Date, which
 * would shift wall times that fall in the BROWSER's DST gap although they exist in the viewer zone.
 */
export const formatWallPattern = (w: WallTime, pattern: string): string =>
  pattern.replace(/YYYY|MM|DD|HH|hh|mm|ss|A/g, (token) => {
    switch (token) {
      case 'YYYY':
        return pad(w.year, 4)
      case 'MM':
        return pad(w.month)
      case 'DD':
        return pad(w.day)
      case 'HH':
        return pad(w.hour)
      case 'hh':
        return pad(w.hour % 12 === 0 ? 12 : w.hour % 12)
      case 'mm':
        return pad(w.minute)
      case 'ss':
        return pad(w.second ?? 0)
      default:
        return w.hour < 12 ? 'AM' : 'PM'
    }
  })

/** The date-time pattern of the pickers in the formatting locale ("DD.MM.YYYY HH:mm" for de-DE, "MM/DD/YYYY hh:mm A" for en-US). */
export const dateTimePattern = (locale: string = currentFormatLocale()): string => `${datePattern(locale)} ${timePattern(locale)}`

export interface ZonedDateTimePickerProps extends Omit<DateTimePickerProps, 'value' | 'onChange' | 'valueFormat' | 'defaultValue'> {
  /** The instant (epoch ms or ISO-8601), null when empty. */
  instant: number | string | null
  /** The picked instant (null when cleared); `kind` tells a DST gap (moved forward) or overlap (earlier instant) apart. */
  onInstant: (instant: number | null, kind: WallKind) => void
  /** IANA zone the wall time is shown and typed in (default: the viewer zone, `currentTimeZone()`). */
  zone?: string
  /** The dayjs pattern (default: the formatting locale's date and time). */
  pattern?: string
}

/**
 * Mantine's DateTimePicker on an INSTANT, shown and picked as wall time in the viewer zone (not the browser's). A zone suffix ("CST")
 * shows when that zone differs from the browser's; a picked time in a DST gap or overlap is explained below the input.
 */
export function ZonedDateTimePicker({ instant, onInstant, zone: given, pattern: givenPattern, description, ...rest }: ZonedDateTimePickerProps) {
  const zone = effectiveZone(given ?? currentTimeZone())
  const pattern = givenPattern ?? dateTimePattern()
  const [dst, setDst] = useState<{ kind: WallKind; instant: number } | null>(null)
  const ms = instant === null || instant === '' ? null : typeof instant === 'number' ? instant : Date.parse(instant)
  const suffix = zoneDiffersFromBrowser(zone, ms ?? undefined) ? ` ${zoneShortName(zone, currentFormatLocale(), ms ?? undefined)}` : ''
  const note: ReactNode = dst
    ? dst.kind === 'gap'
      ? t('zone.gap', { zone, time: formatWallPattern(instantToWall(dst.instant, zone), pattern) })
      : t('zone.overlap', { zone })
    : null
  return (
    <DateTimePicker
      {...rest}
      value={ms === null || Number.isNaN(ms) ? null : instantToPicker(ms, zone)}
      valueFormat={(value) => {
        const wall = parseWall(String(value))
        return wall ? formatWallPattern(wall, pattern) + suffix : String(value)
      }}
      title={suffix ? t('zone.inZone', { zone }) : undefined}
      data-zone={zone}
      description={note ? <>{description ? <>{description} · </> : null}<span data-testid="keel-dst-note">{note}</span></> : description}
      onChange={(value) => {
        const picked = pickerToInstant(value === null ? null : String(value), zone)
        setDst(picked && picked.kind !== 'ok' ? { kind: picked.kind, instant: picked.instant } : null)
        onInstant(picked ? picked.instant : null, picked?.kind ?? 'ok')
      }}
    />
  )
}
