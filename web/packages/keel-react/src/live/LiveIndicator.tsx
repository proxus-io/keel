import { Box, Tooltip } from '@mantine/core'
import { t } from '../i18n/i18n'
import { useLiveStatus } from './LiveUpdates'

const colors = { connected: 'var(--mantine-color-green-6)', connecting: 'var(--mantine-color-yellow-6)', offline: 'var(--mantine-color-gray-5)' }

/** A small dot in the shell header: green = live updates on, yellow = connecting, grey = reconnecting; hidden when off. */
export function LiveIndicator() {
  const status = useLiveStatus()
  if (status === 'off') return null
  const label = status === 'connected' ? t('live.connected') : status === 'connecting' ? t('live.connecting') : t('live.offline')
  return (
    <Tooltip label={label}>
      <Box
        role="status"
        aria-label={label}
        data-testid="keel-live"
        data-status={status}
        tabIndex={0}
        style={{ display: 'inline-flex', alignItems: 'center', justifyContent: 'center', width: 20, height: 28 }}
      >
        <Box component="span" style={{ width: 8, height: 8, borderRadius: '50%', background: colors[status] }} />
      </Box>
    </Tooltip>
  )
}
