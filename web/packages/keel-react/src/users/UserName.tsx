import { Text } from '@mantine/core'
import { shortGuid } from '../format'
import { t } from '../i18n/i18n'
import { useUserRef } from './hooks'
import { userDisplay } from './users'

/**
 * The name of the tenant user `id` (a `[UserReference]` member value): resolved through the batched `/api/users/lookup?ids=` cache.
 * Unknown or invisible ids show a short id (as before); deactivated users are dimmed and marked.
 */
export function UserName({ id, size = 'sm' }: { id: string; size?: 'xs' | 'sm' }) {
  const ref = useUserRef(id)
  const item = ref.data
  if (!item) {
    return (
      <Text span ff="monospace" fz="xs" title={id} data-testid="keel-user-name" data-resolved="false">
        {shortGuid(id)}
      </Text>
    )
  }
  return (
    <Text span fz={size} c={item.active ? undefined : 'dimmed'} title={id} data-testid="keel-user-name" data-resolved="true">
      {userDisplay(id, item)}
      {item.active ? null : ` (${t('users.inactive')})`}
    </Text>
  )
}
