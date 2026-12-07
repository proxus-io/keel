import { Alert, Button, Group, Modal, Stack, Text, TextInput, getDefaultZIndex } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useState } from 'react'
import { errorMessage } from '../api/client'
import { useMeta } from '../api/hooks'
import { useWriteObjectSet, type ObjectSetInfo } from '../api/objectSetsApi'
import { currentLocale, t } from '../i18n/i18n'
import { findEntity } from '../model'
import { FilterBuilder } from '../views/list/filterBuilder/FilterBuilder'
import { filterScope } from '../views/list/filterBuilder/filterScope'
import { criteriaToFilter } from '../views/list/filterBuilder/fromCriteria'
import { compileFilter, emptyGroup, filterFields, invalidConditions, withinLimits, type FilterGroup } from '../views/list/filterBuilder/filterTree'
import { CAPTION_MAX, captionUpdate, setChoices } from './objectSetModel'

export interface ObjectSetEditDialogProps {
  /** The set to edit (null: closed). */
  set: ObjectSetInfo | null
  /** Every set of the caller (offered as nested "In object set" conditions). */
  sets: readonly ObjectSetInfo[]
  onClose: () => void
}

/** Edits a stored set's caption and conditions in the filter builder (name, entity, scope and traversal stay); asks before discarding. */
export function ObjectSetEditDialog({ set, sets, onClose }: ObjectSetEditDialogProps) {
  const [confirming, setConfirming] = useState(false)
  const [dirty, setDirty] = useState(false)
  const close = () => {
    setConfirming(false)
    setDirty(false)
    onClose()
  }
  const requestClose = () => (dirty ? setConfirming(true) : close())
  const caption = set?.caption ?? ''
  return (
    <>
      <Modal opened={!!set} onClose={requestClose} title={t('objectSets.editTitle', { caption })} size="xl" data-testid="keel-object-set-edit">
        {set ? <EditForm key={`${set.name}:${set.version}`} set={set} sets={sets} onDirty={setDirty} onCancel={requestClose} onSaved={close} /> : null}
      </Modal>
      <Modal
        opened={confirming}
        onClose={() => setConfirming(false)}
        title={t('objectSets.discardTitle')}
        centered
        zIndex={getDefaultZIndex('max')}
        data-testid="keel-object-set-discard"
      >
        <Stack gap="md">
          <Text fz="sm">{t('objectSets.discardMessage')}</Text>
          <Group justify="flex-end" gap="xs">
            <Button variant="default" size="xs" onClick={() => setConfirming(false)} data-testid="keel-object-set-keep">
              {t('objectSets.keepEditing')}
            </Button>
            <Button variant="light" color="red" size="xs" onClick={close} data-testid="keel-object-set-discard-confirm">
              {t('objectSets.discard')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </>
  )
}

interface EditFormProps {
  set: ObjectSetInfo
  sets: readonly ObjectSetInfo[]
  onDirty: (dirty: boolean) => void
  onCancel: () => void
  onSaved: () => void
}

function EditForm({ set, sets, onDirty, onCancel, onSaved }: EditFormProps) {
  const meta = useMeta().data
  const write = useWriteObjectSet()
  const entity = findEntity(meta, set.entity)
  const fields = entity ? filterFields(entity) : []
  const scope = entity ? filterScope(meta, entity) : undefined
  const choices = setChoices(sets, set.entity).filter((c) => c.name !== set.name)
  const [initial] = useState(() => {
    if (!entity || !scope) return { group: emptyGroup('and'), editable: false }
    if (!set.criteria) return { group: emptyGroup('and'), editable: true }
    const decoded = criteriaToFilter(set.criteria, fields, { scope, setCaption: (name) => choices.find((c) => c.name === name)?.caption })
    return { group: decoded.group ?? emptyGroup('and'), editable: decoded.dropped === 0 }
  })
  const [caption, setCaption] = useState(set.caption)
  const [draft, setDraft] = useState<FilterGroup>(initial.group)
  const [checked, setChecked] = useState(false)
  const invalid = initial.editable ? invalidConditions(draft, fields, scope) : new Set<string>()
  const captionProblem = caption.trim().length === 0 || caption.length > CAPTION_MAX
  const markDirty = () => onDirty(true)
  const save = () => {
    setChecked(true)
    if (captionProblem || invalid.size > 0 || (initial.editable && !withinLimits(draft))) return
    const id = set.id
    if (id === null) return
    const criteria = initial.editable ? compileFilter(draft, fields, scope) : set.criteria
    write.mutate(
      {
        kind: 'update',
        id,
        version: set.version,
        input: {
          name: set.name,
          ...captionUpdate(set, currentLocale(), caption.trim()),
          entity: set.entity,
          scope: set.scope === 'tenant' ? 'tenant' : 'user',
          criteria,
          traverse: set.traverse,
          sort: set.sort,
        },
      },
      {
        onSuccess: () => {
          notifications.show({ color: 'green', title: t('objectSets.title'), message: t('objectSets.saved', { caption: caption.trim() }) })
          onSaved()
        },
      },
    )
  }
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault()
        save()
      }}
    >
      <Stack gap="sm">
        <TextInput
          label={t('objectSets.caption')}
          value={caption}
          maxLength={CAPTION_MAX}
          required
          error={checked && captionProblem ? t('objectSets.captionRequired') : undefined}
          onChange={(e) => {
            setCaption(e.currentTarget.value)
            markDirty()
          }}
          data-testid="keel-object-set-edit-caption"
        />
        <Text fz="sm" fw={500}>
          {t('objectSets.criteria', { entity: entity?.caption ?? set.entity })}
        </Text>
        {initial.editable ? (
          <FilterBuilder
            value={draft}
            onChange={(next) => {
              setDraft(next)
              markDirty()
            }}
            fields={fields}
            scope={scope}
            invalid={checked ? invalid : new Set<string>()}
            sets={choices}
          />
        ) : (
          <Alert color="gray" variant="light" data-testid="keel-object-set-criteria-readonly">
            {t('objectSets.criteriaReadOnly')}
          </Alert>
        )}
        {checked && invalid.size > 0 ? (
          <Alert color="red" variant="light">
            {t('filter.incomplete')}
          </Alert>
        ) : null}
        {write.error ? (
          <Alert color="red" variant="light" data-testid="keel-object-set-error">
            {errorMessage(write.error)}
          </Alert>
        ) : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onCancel}>
            {t('common.cancel')}
          </Button>
          <Button type="submit" loading={write.isPending} data-testid="keel-object-set-edit-save">
            {t('common.save')}
          </Button>
        </Group>
      </Stack>
    </form>
  )
}
