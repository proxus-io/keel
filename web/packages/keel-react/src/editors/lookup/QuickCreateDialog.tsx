import { zodResolver } from '@hookform/resolvers/zod'
import { Alert, Button, Group, Loader, Modal, Stack } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useMemo, useState } from 'react'
import { useForm, type Control, type Resolver } from 'react-hook-form'
import { splitErrorRecord } from '../../actions/actions'
import { KeelApiError } from '../../api/client'
import { useCreateObject, useNewObject } from '../../api/hooks'
import type { EntityMeta, Row } from '../../api/types'
import { useKeel } from '../../context'
import { t } from '../../i18n/i18n'
import { detailMembers, isEditable } from '../../model'
import { createBody, toFormValues, type FormValues } from '../../schema/formValues'
import { entityFormSchema } from '../../schema/metaZod'
import { MemberField } from '../../views/detail/MemberField'

export interface QuickCreateDialogProps {
  opened: boolean
  onClose: () => void
  /** The referenced entity (the caller checked `operations.create`). */
  entity: EntityMeta
  /** Called with the created object (as returned by the server); the dialog closes itself. */
  onCreated: (row: Row) => void
}

/** Members a quick-create form shows: the detail view's members the caller may set on create. */
export const quickCreateMembers = (entity: EntityMeta) => detailMembers(entity).filter((m) => !m.calculated && isEditable(entity, m, 'create'))

/**
 * "New…" of a lookup: the referenced entity's create form in a modal (members of its detail view the caller may create, server defaults
 * from GET /new, the same zod validation). The server still decides: a 403 or validation errors are shown here, field errors on their
 * fields. On success the created object is passed to `onCreated` (the lookup selects it).
 */
export function QuickCreateDialog(props: QuickCreateDialogProps) {
  return (
    <Modal
      opened={props.opened}
      onClose={props.onClose}
      title={t('lookup.newTitle', { entity: props.entity.caption })}
      size="lg"
      data-testid="keel-lookup-create"
    >
      {props.opened && <Loading {...props} />}
    </Modal>
  )
}

function Loading(props: QuickCreateDialogProps) {
  const fresh = useNewObject(props.entity.id, props.entity.operations.create)
  if (fresh.isPending && props.entity.operations.create) return <Loader size="sm" />
  return <CreateForm {...props} fresh={fresh.data ?? null} />
}

function CreateForm({ entity, onClose, onCreated, fresh }: QuickCreateDialogProps & { fresh: Row | null }) {
  const { newObjectDefaults } = useKeel()
  const members = useMemo(() => quickCreateMembers(entity), [entity])
  const defaults = useMemo(() => newObjectDefaults(entity), [entity, newObjectDefaults])
  const form = useForm<FormValues>({
    resolver: zodResolver(entityFormSchema(entity, 'create', members)) as unknown as Resolver<FormValues>,
    defaultValues: toFormValues(members, { ...(fresh ?? {}), ...defaults }),
    mode: 'onTouched',
  })
  const create = useCreateObject(entity.id)
  const [general, setGeneral] = useState<string[]>([])
  const control = form.control as Control<FormValues>

  const submit = form.handleSubmit(async (values) => {
    setGeneral([])
    try {
      const { object } = await create.mutateAsync(createBody(entity, members, values, defaults))
      notifications.show({ color: 'green', message: t('lookup.created', { entity: entity.caption }) })
      onCreated(object)
      onClose()
    } catch (error) {
      if (error instanceof KeelApiError && error.status === 400) {
        const split = splitErrorRecord(error.fieldErrors, members)
        for (const [name, message] of Object.entries(split.fields)) form.setError(name, { type: 'server', message }, { shouldFocus: true })
        setGeneral(split.general.length > 0 || Object.keys(split.fields).length > 0 ? split.general : [error.message])
      } else {
        setGeneral([error instanceof Error ? error.message : String(error)])
      }
    }
  })

  return (
    <form
      onSubmit={(e) => {
        // A nested form (inside the detail form's DOM tree via the portal's React tree) must not submit the outer one.
        e.stopPropagation()
        void submit(e)
      }}
      data-testid="keel-lookup-create-form"
    >
      <Stack gap="sm">
        {general.length > 0 && (
          <Alert color="red" variant="light" data-testid="keel-lookup-create-error">
            {general.join(' ')}
          </Alert>
        )}
        {members.map((m) => (
          <MemberField key={m.name} entity={entity} member={m} control={control} readOnly={false} object={null} />
        ))}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            {t('common.cancel')}
          </Button>
          <Button type="submit" loading={create.isPending} data-testid="keel-lookup-create-submit">
            {t('lookup.create')}
          </Button>
        </Group>
      </Stack>
    </form>
  )
}
