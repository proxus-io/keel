// The pulsing "live" dot of a widget header; its tooltip says when points last arrived ("updated 4 seconds ago"), measured when the
// tooltip opens (no timer while closed).

import { Tooltip } from '@mantine/core'
import { useState } from 'react'
import { currentFormatLocale, t } from '../../i18n/i18n'
import type { LiveFeed } from '../data/live'

/** "4 seconds ago" / "now" in the format locale. */
export const agoText = (ms: number): string => {
  const seconds = Math.max(0, Math.round(ms / 1000))
  const rtf = new Intl.RelativeTimeFormat(currentFormatLocale(), { numeric: 'auto', style: 'long' })
  if (seconds < 60) return rtf.format(-seconds, 'second')
  if (seconds < 3600) return rtf.format(-Math.round(seconds / 60), 'minute')
  return rtf.format(-Math.round(seconds / 3600), 'hour')
}

export function LiveDot({ feed, fallbackAt }: { feed: LiveFeed; fallbackAt: number }) {
  const [label, setLabel] = useState(() => t('dashview.live'))
  const measure = () => {
    const at = feed.lastAt || fallbackAt
    setLabel(at > 0 ? t('dashview.liveUpdated', { ago: agoText(Date.now() - at) }) : t('dashview.live'))
  }
  return (
    <Tooltip label={label} withinPortal openDelay={150}>
      <span className="keel-dash-live-dot" role="status" aria-label={t('dashview.live')} tabIndex={0}
        onMouseEnter={measure} onFocus={measure} data-testid="keel-dash-live-dot" />
    </Tooltip>
  )
}
