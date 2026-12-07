import { Button, Group, Paper, Text } from '@mantine/core'
import { IconEye } from '@tabler/icons-react'
import { useKeel } from '../context'
import { currentTimeZone, t } from '../i18n/i18n'
import { useI18n } from '../i18n/I18nContext'

/** Sticky banner of a read-only view-as session: "Viewing as Sales · read-only · until 14:32 · [Exit]". Renders nothing otherwise. */
export function ViewAsBanner() {
  const { viewAs, exitViewAs } = useKeel()
  const { formatLocale: locale } = useI18n()
  if (!viewAs) return null
  const time = new Intl.DateTimeFormat(locale, { hour: '2-digit', minute: '2-digit', timeZone: currentTimeZone() }).format(new Date(viewAs.expiresAt))
  return (
    <Paper
      role="status"
      bg="orange.6"
      c="white"
      radius={0}
      px="sm"
      py={6}
      style={{ position: 'sticky', top: 'var(--app-shell-header-offset, 0px)', zIndex: 150 }}
      data-testid="keel-view-as-banner"
    >
      <Group justify="space-between" wrap="nowrap" gap="xs">
        <Group gap={6} wrap="nowrap">
          <IconEye size={16} aria-hidden />
          <Text fz="sm" fw={600}>
            {t('viewAs.banner', { roles: viewAs.roles.join(', '), time })}
          </Text>
        </Group>
        <Button size="compact-xs" variant="white" color="orange" onClick={exitViewAs} data-testid="keel-view-as-exit">
          {t('viewAs.exit')}
        </Button>
      </Group>
    </Paper>
  )
}
