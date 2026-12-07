import { Alert, Anchor, Badge, Button, Checkbox, Group, Loader, Modal, Paper, Stack, Text, Textarea, Title, Tooltip } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconArrowLeft, IconUser } from '@tabler/icons-react'
import { Link, useParams } from '@tanstack/react-router'
import { useState } from 'react'
import type { UserDetail } from '../api/usersTypes'
import { formatDateTime } from '../format'
import { t } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ProblemAlert, ViewProblem } from '../views/common/ProblemAlert'
import { useUser, useUserMutations } from './hooks'
import { UserHistory } from './UserHistory'
import { RoleBadges } from './UsersPage'
import { canToggle, initialSelection, reasonKey, roleDiff, rolesToSave, toggleReason, toggleRole } from './users'

const MAX_REASON = 500

/** One user (route `/_keel/users/$userId`): identity, role assignment, activation and the audited changes. */
export function UserDetailPage() {
  const { userId } = useParams({ strict: false }) as { userId: string }
  const user = useUser(userId)
  if (user.isPending) return <Loader size="sm" m="xl" aria-label={t('common.loading')} />
  if (user.isError) return <ViewProblem error={user.error}><Anchor component={Link} to={paths.users()}>{t('users.back')}</Anchor></ViewProblem>
  // Remount the editor when the stored version changes, so it starts from what is saved.
  return <UserEditorPanel key={`${user.data.id}:${user.data.version}`} detail={user.data} />
}

function UserEditorPanel({ detail }: { detail: UserDetail }) {
  const mutations = useUserMutations(detail.id)
  const [selected, setSelected] = useState<string[]>(() => initialSelection(detail))
  const [reason, setReason] = useState('')
  const [confirm, setConfirm] = useState(false)
  const [statusReason, setStatusReason] = useState('')
  const next = rolesToSave(detail, selected)
  const diff = roleDiff(detail.roles, next)
  const failure = mutations.setRoles.error
  const name = detail.name || t('users.unnamed')
  const version = detail.version
  const active = detail.active

  const save = () =>
    mutations.setRoles.mutate(
      { roles: next, version, reason },
      { onSuccess: () => notifications.show({ color: 'green', message: t('users.saved') }) },
    )
  const changeStatus = () =>
    mutations.setActive.mutate(
      { active: !active, version, reason: statusReason },
      {
        onSuccess: () => {
          setConfirm(false)
          notifications.show({ color: 'green', message: active ? t('users.deactivated') : t('users.activated') })
        },
      },
    )

  return (
    <Stack gap="md" data-testid="keel-user-detail" maw={900}>
      <Anchor component={Link} to={paths.users()} fz="sm"><Group gap={4}><IconArrowLeft size={14} />{t('users.back')}</Group></Anchor>
      <Group gap="xs" justify="space-between">
        <Group gap="xs">
          <IconUser size={22} aria-hidden />
          <Title order={3} data-testid="keel-user-name-title">{name}</Title>
          {detail.self ? <Badge variant="light">{t('users.you')}</Badge> : null}
          {detail.administrative ? <Badge variant="light" color="grape">{t('users.administrative')}</Badge> : null}
          <Badge variant="light" color={active ? 'green' : 'gray'} data-testid="keel-user-status">
            {active ? t('users.status.active') : t('users.status.inactive')}
          </Badge>
        </Group>
        <Tooltip label={t(reasonKey(detail.editReason))} disabled={detail.canChangeStatus}>
          <Button variant={active ? 'light' : 'filled'} color={active ? 'red' : 'green'} disabled={!detail.canChangeStatus}
            onClick={() => setConfirm(true)} data-testid="keel-user-toggle-active">
            {active ? t('users.deactivate') : t('users.activate')}
          </Button>
        </Tooltip>
      </Group>
      <Paper withBorder p="sm">
        <Stack gap={4}>
          {detail.email ? <Text fz="sm" data-testid="keel-user-email">{detail.email}</Text> : null}
          <Text fz="xs" c="dimmed" ff="monospace">{detail.id}</Text>
          <Text fz="sm">{t('users.firstSeen')}: {formatDateTime(detail.firstSeen)} · {t('users.lastSeen')}: {formatDateTime(detail.lastSeen)}</Text>
          <Group gap="xs"><Text fz="sm" fw={500}>{t('users.effectiveRoles')}:</Text><RoleBadges user={detail} /></Group>
        </Stack>
      </Paper>
      {failure ? <ProblemAlert error={failure} /> : null}
      <Stack gap="xs" component="form" onSubmit={(e) => (e.preventDefault(), detail.canEdit && diff.changed && save())}>
        <Title order={4}>{t('users.roles')}</Title>
        <Text fz="sm" c="dimmed">{t('users.rolesIntro')}</Text>
        {!detail.canEdit ? <Alert color="gray" data-testid="keel-user-readonly">{t(reasonKey(detail.editReason))}</Alert> : null}
        {detail.assignable.length === 0 ? <Text fz="sm" c="dimmed">{t('users.noAssignable')}</Text> : null}
        {detail.assignable.map((role) => {
          const why = toggleReason(detail, role)
          const box = (
            <Checkbox
              label={role.administrative ? `${role.name} (${t('users.adminRole')})` : role.name}
              checked={selected.includes(role.name)}
              disabled={!canToggle(detail, role)}
              onChange={(e) => setSelected(toggleRole(selected, role.name, e.currentTarget.checked))}
              description={why ? t(why) : undefined}
              data-testid="keel-user-role"
              data-role={role.name}
            />
          )
          return <div key={role.name}>{box}</div>
        })}
        <Group gap="xs">
          <Text fz="sm" fw={500}>{t('users.tokenRoles')}:</Text>
          {detail.tokenRoles.length === 0 ? <Text fz="sm" c="dimmed">{t('users.noTokenRoles')}</Text> : null}
          {detail.tokenRoles.map((r) => <Badge key={r} size="sm" variant="outline" tt="none">{r}</Badge>)}
        </Group>
        <Text fz="xs" c="dimmed">{t('users.tokenRolesHint')}</Text>
        {detail.canEdit ? (
          <>
            <Textarea label={t('users.reason')} value={reason} onChange={(e) => setReason(e.currentTarget.value)} maxLength={MAX_REASON}
              autosize minRows={1} data-testid="keel-user-reason" />
            <Group>
              <Button type="submit" disabled={!diff.changed} loading={mutations.setRoles.isPending} data-testid="keel-user-save">{t('users.save')}</Button>
            </Group>
          </>
        ) : null}
      </Stack>
      <UserHistory id={detail.id} />
      <Modal opened={confirm} onClose={() => setConfirm(false)} title={t(active ? 'users.deactivateTitle' : 'users.activateTitle', { name })}
        data-testid="keel-user-confirm">
        <Stack gap="sm">
          <Text fz="sm">{active ? t('users.deactivateBody') : t('users.activateBody')}</Text>
          <Textarea label={t('users.reason')} value={statusReason} onChange={(e) => setStatusReason(e.currentTarget.value)} maxLength={MAX_REASON}
            autosize minRows={1} data-testid="keel-user-status-reason" />
          {mutations.setActive.error ? <ProblemAlert error={mutations.setActive.error} /> : null}
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setConfirm(false)}>{t('common.cancel')}</Button>
            <Button color={active ? 'red' : 'green'} loading={mutations.setActive.isPending} onClick={changeStatus} data-testid="keel-user-confirm-button">
              {active ? t('users.deactivate') : t('users.activate')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}
