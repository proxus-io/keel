import { Alert, Button, Group, Modal, SegmentedControl, Stack, Text, TextInput } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { useState } from 'react'
import { errorMessage } from '../api/client'
import { useWriteObjectSet } from '../api/objectSetsApi'
import type { Criteria } from '../api/criteriaTypes'
import type { EntityMeta } from '../api/types'
import { t } from '../i18n/i18n'
import { CAPTION_MAX, nameError, suggestName } from './objectSetModel'

export interface SaveObjectSetDialogProps {
  entity: EntityMeta
  filter: Criteria | null
  canShare: boolean
  opened: boolean
  onClose: () => void
}

/** "Save current filter as object set…": caption, name (proposed from the caption until edited) and scope. */
export function SaveObjectSetDialog({ entity, filter, canShare, opened, onClose }: SaveObjectSetDialogProps) {
  return (
    <Modal opened={opened} onClose={onClose} title={t('objectSets.saveTitle')} data-testid="keel-object-set-save">
      {opened && <SaveForm entity={entity} filter={filter} canShare={canShare} onClose={onClose} />}
    </Modal>
  )
}

function SaveForm({ entity, filter, canShare, onClose }: Omit<SaveObjectSetDialogProps, 'opened'>) {
  const [caption, setCaption] = useState('')
  const [name, setName] = useState('')
  const [nameEdited, setNameEdited] = useState(false)
  const [scope, setScope] = useState<'user' | 'tenant'>('user')
  const [checked, setChecked] = useState(false)
  const write = useWriteObjectSet()
  const effectiveName = nameEdited ? name : suggestName(caption)
  const nameProblem = nameError(effectiveName)
  const captionProblem = caption.trim().length === 0 || caption.length > CAPTION_MAX
  const save = () => {
    setChecked(true)
    if (nameProblem || captionProblem) return
    const text = caption.trim()
    write.mutate(
      { kind: 'create', input: { name: effectiveName, caption: text, entity: entity.id, scope, criteria: filter } },
      {
        onSuccess: () => {
          notifications.show({ color: 'green', title: t('objectSets.title'), message: t('objectSets.saved', { caption: text }) })
          onClose()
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
          data-autofocus
          error={checked && captionProblem ? t('objectSets.captionRequired') : undefined}
          onChange={(e) => setCaption(e.currentTarget.value)}
          data-testid="keel-object-set-caption"
        />
        <TextInput
          label={t('objectSets.name')}
          description={t('objectSets.nameHint')}
          value={effectiveName}
          maxLength={80}
          required
          error={checked && nameProblem ? t(nameProblem) : undefined}
          onChange={(e) => {
            setNameEdited(true)
            setName(e.currentTarget.value)
          }}
          data-testid="keel-object-set-name"
        />
        {canShare ? (
          <Stack gap={4}>
            <Text fz="sm" fw={500}>
              {t('objectSets.scope')}
            </Text>
            <SegmentedControl
              size="xs"
              data={[
                { value: 'user', label: t('objectSets.scopeUser') },
                { value: 'tenant', label: t('objectSets.scopeTenant') },
              ]}
              value={scope}
              onChange={(v) => setScope(v === 'tenant' ? 'tenant' : 'user')}
              data-testid="keel-object-set-scope"
            />
            <Text c="dimmed" fz="xs">
              {t('objectSets.scopeHint')}
            </Text>
          </Stack>
        ) : null}
        {write.error ? (
          <Alert color="red" variant="light" data-testid="keel-object-set-error">
            {errorMessage(write.error)}
          </Alert>
        ) : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose}>
            {t('common.cancel')}
          </Button>
          <Button type="submit" loading={write.isPending} data-testid="keel-object-set-submit">
            {t('common.save')}
          </Button>
        </Group>
      </Stack>
    </form>
  )
}
