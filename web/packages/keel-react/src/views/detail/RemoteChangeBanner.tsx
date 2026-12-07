import { Alert, Button, Group, Text } from '@mantine/core'
import { t } from '../../i18n/i18n'

export interface RemoteChangeBannerProps {
  op: 'update' | 'delete'
  onReload: () => void
  onDismiss: () => void
}

/** Shown on a dirty form when someone else changed or deleted its object (live updates); the form keeps the typed values. */
export function RemoteChangeBanner({ op, onReload, onDismiss }: RemoteChangeBannerProps) {
  return (
    <Alert
      color="blue"
      variant="light"
      role="alert"
      data-testid="keel-remote-change"
      title={op === 'delete' ? t('detail.remoteDeleted') : t('detail.remoteChanged')}
    >
      <Text fz="sm">{t('detail.remoteDetail')}</Text>
      <Group gap="xs" mt="xs">
        <Button size="xs" variant="default" onClick={onReload} data-testid="keel-remote-reload">
          {t('common.reload')}
        </Button>
        <Button size="xs" variant="subtle" onClick={onDismiss} data-testid="keel-remote-dismiss">
          {t('detail.keepEditing')}
        </Button>
      </Group>
    </Alert>
  )
}
