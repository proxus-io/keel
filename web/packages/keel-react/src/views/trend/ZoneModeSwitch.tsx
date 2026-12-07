import { SegmentedControl, Text } from '@mantine/core'
import type { ZoneMode } from '../../api/calendarTypes'
import { t } from '../../i18n/i18n'
import { ZONE_SWITCH } from './zoneMode'

/** "Plant time / My time / UTC" (`zoneMode` business / viewer / utc) of a trend or dashboard over entities with a business zone. */
export function ZoneModeSwitch({ value, onChange }: { value: ZoneMode; onChange: (mode: ZoneMode) => void }) {
  return (
    <SegmentedControl
      size="xs"
      aria-label={t('zoneMode.label')}
      data-testid="keel-zone-mode"
      data-value={value}
      value={value}
      onChange={(v) => {
        const mode = ZONE_SWITCH.find((m) => m === v)
        if (mode) onChange(mode)
      }}
      data={ZONE_SWITCH.map((m) => ({ value: m, label: t(`zoneMode.${m}`) }))}
    />
  )
}

/** The zone suffix next to times shown in another zone than the viewer's ("· Europe/Berlin"); nothing when null. */
export function ZoneSuffix({ suffix }: { suffix: string | null }) {
  if (!suffix) return null
  return (
    <Text component="span" fz="xs" c="dimmed" data-testid="keel-zone-suffix">
      {suffix}
    </Text>
  )
}
