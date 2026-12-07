import { Button, Group, Modal, Stack, Text, getDefaultZIndex } from '@mantine/core'
import { t } from '../../i18n/i18n'

export interface UnsavedChangesDialogProps {
  opened: boolean
  /** Caption of the edited entity (for the message). */
  entityCaption: string
  /** Offer Save (read-only forms only offer Don't save / Cancel). */
  canSave: boolean
  saving: boolean
  onStay: () => void
  onDiscard: () => void
  onSave: () => void
}

/** "Save / Don't save / Cancel" for a form with unsaved changes (leaving its page, closing its tab or drawer). */
export function UnsavedChangesDialog({ opened, entityCaption, canSave, saving, onStay, onDiscard, onSave }: UnsavedChangesDialogProps) {
  return (
    // Above every other overlay: the form asking may itself sit in a drawer or modal (Mantine's default z-index is shared by all of them).
    <Modal opened={opened} onClose={onStay} title={t('detail.leaveTitle')} centered zIndex={getDefaultZIndex('max')} data-testid="keel-leave-dialog">
      <Stack gap="md">
        <Text fz="sm">{t('detail.leaveMessage', { entity: entityCaption })}</Text>
        <Group justify="flex-end" gap="xs">
          <Button variant="default" size="xs" onClick={onStay} disabled={saving} data-testid="keel-leave-stay">
            {t('common.cancel')}
          </Button>
          <Button variant="light" color="red" size="xs" onClick={onDiscard} disabled={saving} data-testid="keel-leave-discard">
            {t('detail.leaveDiscard')}
          </Button>
          {canSave ? (
            <Button size="xs" onClick={onSave} loading={saving} data-autofocus data-testid="keel-leave-save">
              {t('detail.leaveSave')}
            </Button>
          ) : null}
        </Group>
      </Stack>
    </Modal>
  )
}
