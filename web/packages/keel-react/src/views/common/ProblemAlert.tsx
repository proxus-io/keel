import { Alert, Button, Stack, Text } from '@mantine/core'
import { IconAlertTriangle, IconLock, IconSearchOff } from '@tabler/icons-react'
import type { ReactNode } from 'react'
import { errorMessage, KeelApiError } from '../../api/client'
import { t } from '../../i18n/i18n'

/** Inline display of an API error (ProblemDetails detail/title) with a status-specific title and the server's trace id (for support). */
export function ProblemAlert({ error, title, onRetry }: { error: unknown; title?: string; onRetry?: () => void }) {
  const status = error instanceof KeelApiError ? error.status : undefined
  const heading =
    title ??
    (status === 403
      ? t('error.accessDenied')
      : status === 404
        ? t('error.notFoundTitle')
        : status === 409
          ? t('error.conflict')
          : status === 400
            ? t('error.invalidRequest')
            : status === 503
              ? t('error.unavailable')
              : t('error.generic'))
  const traceId = error instanceof KeelApiError ? error.traceId : undefined
  const icon = status === 403 ? <IconLock size={18} /> : status === 404 ? <IconSearchOff size={18} /> : <IconAlertTriangle size={18} />
  return (
    <Alert color={status === 404 ? 'gray' : 'red'} variant="light" title={heading} icon={icon} role="alert">
      <Stack gap="xs" align="flex-start">
        <Text size="sm">{errorMessage(error)}</Text>
        {traceId ? (
          <Text size="xs" c="dimmed" data-testid="problem-trace-id" style={{ userSelect: 'all' }}>
            {t('error.traceId', { id: traceId })}
          </Text>
        ) : null}
        {onRetry ? (
          <Button size="xs" variant="default" onClick={onRetry}>
            {t('common.retry')}
          </Button>
        ) : null}
      </Stack>
    </Alert>
  )
}

/** Full-page state for 403/404 and other load failures of a view. */
export function ViewProblem({ error, children }: { error: unknown; children?: ReactNode }) {
  return (
    <Stack maw={560} mx="auto" mt="xl">
      <ProblemAlert error={error} />
      {children}
    </Stack>
  )
}
