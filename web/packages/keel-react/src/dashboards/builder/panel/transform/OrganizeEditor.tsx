import { ActionIcon, Box, Button, Checkbox, Group, Stack, Text, TextInput } from '@mantine/core'
import { IconArrowDown, IconArrowUp, IconPlus } from '@tabler/icons-react'
import { useState } from 'react'
import { currentLocale, t } from '../../../../i18n/i18n'
import type { LocalText, OrganizeTransformation } from '../../../model/doc'
import { localText, setLocalText } from '../../model/localText'
import { clean, RefSelect, type EditorProps } from './fieldInputs'

/** The rows of the organize editor: ordered fields first, then the input's fields, then names only the settings know. */
export const organizeRows = (value: OrganizeTransformation, fields: readonly string[]): string[] => {
  const known = [...fields, ...(value.exclude ?? []), ...Object.keys(value.rename ?? {})]
  const order = (value.order ?? []).filter((f, i, all) => all.indexOf(f) === i)
  return [...order, ...[...new Set(known)].filter((f) => !order.includes(f))]
}

/** Hide, rename and order fields (checkbox, display name, up / down per field; free entry for fields not in the preview). */
export function OrganizeEditor({ value, onChange, fields, refs }: EditorProps<OrganizeTransformation>) {
  const locale = currentLocale()
  const [extra, setExtra] = useState('')
  const rows = organizeRows(value, fields.map((f) => f.value))
  const exclude = value.exclude ?? []
  const set = (patch: Partial<OrganizeTransformation>) => {
    const next = clean({ ...value, ...patch })
    if (next.exclude && !next.exclude.length) delete next.exclude
    if (next.order && !next.order.length) delete next.order
    if (next.rename && !Object.keys(next.rename).length) delete next.rename
    onChange(next)
  }
  const rename = (field: string, text: string) => {
    const map: Record<string, LocalText> = { ...value.rename }
    const nextText = setLocalText(map[field], locale, text)
    if (nextText === '' || (typeof nextText === 'object' && !Object.keys(nextText).length)) delete map[field]
    else map[field] = nextText
    set({ rename: map })
  }
  const move = (i: number, delta: -1 | 1) => {
    const order = [...rows]
    const [item] = order.splice(i, 1)
    order.splice(i + delta, 0, item!)
    set({ order })
  }
  return (
    <Stack gap="xs">
      {rows.length === 0 ? <Text fz="xs" c="dimmed">{t('dashbuild.transform.noFields')}</Text> : (
        <Stack gap={2} data-testid="keel-dashbuild-transform-organize">
          {rows.map((field, i) => {
            const label = fields.find((f) => f.value === field)?.label
            const shown = !exclude.includes(field)
            return (
              <Group key={field} gap={4} wrap="nowrap">
                <Checkbox size="xs" checked={shown} aria-label={t('dashbuild.transform.showField', { field })}
                  onChange={(e) => set({ exclude: e.currentTarget.checked ? exclude.filter((f) => f !== field) : [...exclude, field] })} />
                <Box style={{ flex: 1, minWidth: 0 }}>
                  <Text fz="xs" ff="monospace" truncate="end" c={shown ? undefined : 'dimmed'} td={shown ? undefined : 'line-through'}>{field}</Text>
                </Box>
                <TextInput size="xs" w={140} placeholder={label && label !== field ? label : t('dashbuild.transform.rename')} aria-label={t('dashbuild.transform.renameField', { field })}
                  value={localText(value.rename?.[field], locale)} onChange={(e) => rename(field, e.currentTarget.value)} disabled={!shown} />
                <ActionIcon size="sm" variant="subtle" disabled={i === 0} onClick={() => move(i, -1)} aria-label={t('dashbuild.transform.moveFieldUp', { field })}>
                  <IconArrowUp size={12} />
                </ActionIcon>
                <ActionIcon size="sm" variant="subtle" disabled={i === rows.length - 1} onClick={() => move(i, 1)} aria-label={t('dashbuild.transform.moveFieldDown', { field })}>
                  <IconArrowDown size={12} />
                </ActionIcon>
              </Group>
            )
          })}
        </Stack>
      )}
      <Group gap={4} wrap="nowrap">
        <TextInput size="xs" style={{ flex: 1 }} placeholder={t('dashbuild.transform.otherField')} aria-label={t('dashbuild.transform.otherField')} value={extra}
          onChange={(e) => setExtra(e.currentTarget.value)}
          onKeyDown={(e) => {
            if (e.key === 'Enter' && extra.trim()) {
              e.preventDefault()
              set({ order: [...rows, extra.trim()].filter((f, i, all) => all.indexOf(f) === i) })
              setExtra('')
            }
          }} />
        <Button size="compact-xs" variant="subtle" leftSection={<IconPlus size={12} />} disabled={!extra.trim()}
          onClick={() => {
            set({ order: [...rows, extra.trim()].filter((f, i, all) => all.indexOf(f) === i) })
            setExtra('')
          }}>
          {t('dashbuild.transform.addField')}
        </Button>
      </Group>
      <RefSelect value={value.ref} refs={refs} onChange={(ref) => onChange(clean({ ...value, ref }))} />
    </Stack>
  )
}
