import { ActionIcon, Tooltip } from '@mantine/core'
import { IconHelpHexagon } from '@tabler/icons-react'
import { useNavigate } from '@tanstack/react-router'
import { useMeta } from '../api/hooks'
import { paths } from '../shell/paths'
import { t } from '../i18n/i18n'

/** "Why?" entry point of a detail view: opens the permission debugger for this object. Administrators with the tools on only. */
export function WhyLink({ entityId, id }: { entityId: string; id?: string }) {
  const meta = useMeta()
  const navigate = useNavigate()
  if (!meta.data?.administrative || !meta.data.securityTools) return null
  return (
    <Tooltip label={t('security.whyHint')}>
      <ActionIcon
        onClick={() => void navigate({ to: paths.security(), search: id ? { entity: entityId, object: id } : { entity: entityId } })}
        variant="subtle"
        size="sm"
        aria-label={t('security.why')}
        data-testid="keel-why"
      >
        <IconHelpHexagon size={16} />
      </ActionIcon>
    </Tooltip>
  )
}
