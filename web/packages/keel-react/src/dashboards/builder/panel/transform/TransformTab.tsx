import { Button, Menu, Stack, Text } from '@mantine/core'
import { IconPlus } from '@tabler/icons-react'
import { useState } from 'react'
import { t } from '../../../../i18n/i18n'
import type { DashboardWidget, Transformation } from '../../../model/doc'
import type { QueryResult } from '../../../model/wire'
import { fieldChoices, TRANSFORMATION_KINDS, type TransformStep } from '../../../transform'
import {
  addTransformation, defaultTransformation, duplicateTransformation, indexesAfterInsert, indexesAfterMove, indexesAfterRemove, MAX_TRANSFORMATIONS,
  moveTransformation, removeTransformation, toggleIndex, toggleTransformation, updateTransformation, withTransformations, type FieldChoice,
} from '../../model/transformations'
import { safely } from '../usePreviewResults'
import { TransformCard } from './TransformCard'

const choices = (frames: readonly QueryResult[] | undefined, ref?: string): FieldChoice[] =>
  frames ? safely(() => fieldChoices(ref ? frames.filter((r) => r.ref === ref) : frames), []) : []

/** The widget's transformations: an ordered list of cards (enable, reorder, duplicate, remove, edit, debug) and "Add transformation". */
export function TransformTab({ widget, onChange, input, steps }: {
  widget: DashboardWidget
  onChange: (w: DashboardWidget, group?: string) => void
  /** Frames the first transformation gets (expression queries evaluated, hidden queries dropped); undefined while loading. */
  input: QueryResult[] | undefined
  /** transformSteps over `input`. */
  steps: readonly TransformStep[]
}) {
  const list = widget.transformations ?? []
  const [open, setOpen] = useState<number[]>([])
  const [debug, setDebug] = useState<number[]>([])
  const refs = (widget.queries ?? []).filter((q) => !q.hidden).map((q) => q.ref)
  const set = (next: Transformation[], group?: string) => onChange(withTransformations(widget, next), group)
  const stepInput = (i: number) => steps[i]?.input ?? (i === 0 ? input : undefined)
  const lastOutput = list.length ? steps[list.length - 1]?.output : input

  const add = (kind: Transformation['kind']) => {
    if (list.length >= MAX_TRANSFORMATIONS) return
    set(addTransformation(list, defaultTransformation(kind, choices(lastOutput))))
    setOpen([...open, list.length])
  }
  const move = (from: number, to: number) => {
    if (to < 0 || to >= list.length) return
    set(moveTransformation(list, from, to))
    setOpen(indexesAfterMove(open, from, to))
    setDebug(indexesAfterMove(debug, from, to))
  }
  const remove = (i: number) => {
    set(removeTransformation(list, i))
    setOpen(indexesAfterRemove(open, i))
    setDebug(indexesAfterRemove(debug, i))
  }
  const duplicate = (i: number) => {
    if (list.length >= MAX_TRANSFORMATIONS) return
    set(duplicateTransformation(list, i))
    setOpen([...indexesAfterInsert(open, i + 1), i + 1])
    setDebug(indexesAfterInsert(debug, i + 1))
  }

  return (
    <Stack gap="xs" data-testid="keel-dashbuild-transforms">
      {list.length === 0 ? <Text fz="sm" c="dimmed">{t('dashbuild.transform.none')}</Text> : (
        <Text fz="xs" c="dimmed">{t('dashbuild.transform.intro')}</Text>
      )}
      {list.map((tr, i) => (
        <TransformCard key={i} index={i} count={list.length} value={tr} step={steps[i]} refs={refs}
          fields={choices(stepInput(i), 'ref' in tr ? tr.ref : undefined)} hasData={!!stepInput(i)}
          open={open.includes(i)} onToggleOpen={() => setOpen(toggleIndex(open, i))}
          debug={debug.includes(i)} onToggleDebug={() => setDebug(toggleIndex(debug, i))}
          onChange={(next) => set(updateTransformation(list, i, next), `transform.${i}`)}
          onToggleEnabled={() => set(toggleTransformation(list, i))}
          onMove={(delta) => move(i, i + delta)} onDuplicate={() => duplicate(i)} onRemove={() => remove(i)} />
      ))}
      <Menu position="bottom-start" width={320} shadow="md" withinPortal>
        <Menu.Target>
          <Button size="xs" variant="light" leftSection={<IconPlus size={14} />} style={{ alignSelf: 'flex-start' }} disabled={list.length >= MAX_TRANSFORMATIONS}
            data-testid="keel-dashbuild-add-transform">
            {t('dashbuild.transform.add')}
          </Button>
        </Menu.Target>
        <Menu.Dropdown>
          {TRANSFORMATION_KINDS.map((kind) => (
            <Menu.Item key={kind} onClick={() => add(kind)} data-testid="keel-dashbuild-add-transform-kind" data-kind={kind}>
              <Text fz="sm" fw={500}>{t(`dashexpr.transform.${kind}.title`)}</Text>
              <Text fz="xs" c="dimmed">{t(`dashexpr.transform.${kind}.description`)}</Text>
            </Menu.Item>
          ))}
        </Menu.Dropdown>
      </Menu>
      {list.length >= MAX_TRANSFORMATIONS ? <Text fz="xs" c="dimmed">{t('dashbuild.transform.max', { max: MAX_TRANSFORMATIONS })}</Text> : null}
    </Stack>
  )
}
