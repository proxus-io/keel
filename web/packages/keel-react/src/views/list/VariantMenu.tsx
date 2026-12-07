import { Button, Checkbox, Group, Menu, Modal, Stack, Text, TextInput } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconChevronDown, IconDeviceFloppy, IconRestore, IconTrash } from '@tabler/icons-react'
import { useState } from 'react'
import { errorMessage } from '../../api/client'
import { useDeleteVariant, useSaveVariant } from '../../api/hooks'
import type { ViewVariant, ViewVariantState } from '../../api/types'
import { t } from '../../i18n/i18n'
import { ScheduleMenuItem } from '../../schedules/ScheduleMenuItem'
import type { ScheduleDraft } from '../../schedules/scheduleModel'

export interface VariantMenuProps {
  viewId: string
  variants: readonly ViewVariant[]
  /** The applied variant (null: the view's default state). */
  current: ViewVariant | null
  /** Applies a variant, or the view's default state for null. */
  onApply: (variant: ViewVariant | null) => void
  /** The list's current state to save. */
  capture: () => ViewVariantState
  /** "Schedule…": the export of the current state (absent: not exportable). */
  scheduleDraft?: () => ScheduleDraft | null
}

/**
 * Saved views of a list ("View: name ▾"): pick a variant, save the current state into the applied one, save it as a new one (optionally
 * the default, applied when the list opens), delete the applied one, or reset to the view's default state. Variants are private to the
 * signed-in user; the server validates every saved filter / sort / group field against the user's permissions.
 */
export function VariantMenu({ viewId, variants, current, onApply, capture, scheduleDraft }: VariantMenuProps) {
  const save = useSaveVariant(viewId)
  const remove = useDeleteVariant(viewId)
  const [dialog, setDialog] = useState(false)
  const [name, setName] = useState('')
  const [isDefault, setIsDefault] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const fail = (e: unknown) => notifications.show({ color: 'red', title: t('variants.title'), message: errorMessage(e) })

  const saveCurrent = async () => {
    if (!current) return
    try {
      await save.mutateAsync({ id: current.id, version: current.version, name: current.name, isDefault: current.isDefault, state: capture() })
      notifications.show({ color: 'green', title: t('variants.title'), message: t('variants.saved', { name: current.name }) })
    } catch (e) {
      fail(e)
    }
  }

  const saveAs = async () => {
    setError(null)
    const trimmed = name.trim()
    if (!trimmed) {
      setError(t('variants.enterName'))
      return
    }
    try {
      const state = capture()
      const result = await save.mutateAsync({ name: trimmed, isDefault, state })
      setDialog(false)
      onApply({ id: result.id, version: result.version, name: trimmed, isDefault, state })
    } catch (e) {
      setError(errorMessage(e))
    }
  }

  const deleteCurrent = async () => {
    if (!current) return
    try {
      await remove.mutateAsync(current.id)
      onApply(null)
    } catch (e) {
      fail(e)
    }
  }

  return (
    <>
      <Menu position="bottom-end" shadow="md">
        <Menu.Target>
          <Button size="xs" variant="default" rightSection={<IconChevronDown size={14} />} data-testid="keel-variant-menu">
            {t('variants.current', { name: current?.name ?? t('common.default') })}
          </Button>
        </Menu.Target>
        <Menu.Dropdown>
          <Menu.Item leftSection={<IconRestore size={14} />} onClick={() => onApply(null)}>
            {t('variants.defaultView')}
          </Menu.Item>
          {variants.map((v) => (
            <Menu.Item
              key={v.id}
              data-testid="keel-variant-item"
              onClick={() => onApply(v)}
              rightSection={v.isDefault ? <Text fz="xs" c="dimmed">{t('variants.default')}</Text> : null}
              fw={current?.id === v.id ? 650 : undefined}
            >
              {v.name}
            </Menu.Item>
          ))}
          {current ? (
            <Menu.Item leftSection={<IconDeviceFloppy size={14} />} onClick={() => void saveCurrent()}>
              {t('variants.saveNamed', { name: current.name })}
            </Menu.Item>
          ) : null}
          <Menu.Item
            leftSection={<IconDeviceFloppy size={14} />}
            onClick={() => {
              setName('')
              setIsDefault(false)
              setError(null)
              setDialog(true)
            }}
          >
            {t('variants.saveAs')}
          </Menu.Item>
          {current ? (
            <Menu.Item color="red" leftSection={<IconTrash size={14} />} onClick={() => void deleteCurrent()}>
              {t('variants.deleteNamed', { name: current.name })}
            </Menu.Item>
          ) : null}
          {scheduleDraft ? <ScheduleMenuItem divider draft={scheduleDraft} testId="keel-variant-schedule" /> : null}
        </Menu.Dropdown>
      </Menu>
      <Modal opened={dialog} onClose={() => setDialog(false)} title={t('variants.saveAsTitle')} size="sm">
        <form
          onSubmit={(e) => {
            e.preventDefault()
            void saveAs()
          }}
        >
          <Stack gap="sm">
            <TextInput label={t('common.name')} value={name} onChange={(e) => setName(e.currentTarget.value)} maxLength={100} data-autofocus required error={error} />
            <Checkbox label={t('variants.openByDefault')} checked={isDefault} onChange={(e) => setIsDefault(e.currentTarget.checked)} />
            <Group justify="flex-end" gap="xs">
              <Button variant="default" onClick={() => setDialog(false)}>
                {t('common.cancel')}
              </Button>
              <Button type="submit" loading={save.isPending}>
                {t('common.save')}
              </Button>
            </Group>
          </Stack>
        </form>
      </Modal>
    </>
  )
}
