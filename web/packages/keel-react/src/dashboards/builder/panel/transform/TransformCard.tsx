import { ActionIcon, Badge, Box, Collapse, Group, Menu, Paper, Stack, Switch, Text, Tooltip, UnstyledButton } from '@mantine/core'
import { IconAlertTriangle, IconArrowDown, IconArrowUp, IconBug, IconChevronRight, IconCopy, IconDots, IconTrash } from '@tabler/icons-react'
import { useId } from 'react'
import { t } from '../../../../i18n/i18n'
import type { Transformation } from '../../../model/doc'
import type { TransformStep } from '../../../transform'
import { transformationSummary, type FieldChoice } from '../../model/transformations'
import { KindEditor } from './KindEditors'
import { StepDebug } from './StepDebug'

export interface TransformCardProps {
  index: number
  count: number
  value: Transformation
  step: TransformStep | undefined
  /** Visible query refs (ref selects). */
  refs: readonly string[]
  /** Fields of this step's input frames. */
  fields: readonly FieldChoice[]
  /** Whether the preview delivered data for this step (else field pickers only take free text). */
  hasData: boolean
  open: boolean
  onToggleOpen: () => void
  debug: boolean
  onToggleDebug: () => void
  onChange: (next: Transformation) => void
  onToggleEnabled: () => void
  onMove: (delta: -1 | 1) => void
  onDuplicate: () => void
  onRemove: () => void
}

/** One transformation: kind and summary, enable switch, reorder / duplicate / remove, the collapsible editor and the debug view. */
export function TransformCard(p: TransformCardProps) {
  const id = useId()
  const { value, index, step } = p
  const title = t(`dashexpr.transform.${value.kind}.title`)
  const enabled = !value.disabled
  return (
    <Paper withBorder radius="sm" data-testid="keel-dashbuild-transform-card" data-kind={value.kind} data-index={index}
      style={{ opacity: enabled ? 1 : 0.7, borderColor: step?.issue && enabled ? 'var(--mantine-color-orange-outline)' : undefined }}>
      <Group gap={4} p={6} wrap="nowrap">
        <UnstyledButton onClick={p.onToggleOpen} aria-expanded={p.open} aria-controls={`${id}-body`} style={{ flex: 1, minWidth: 0, borderRadius: 'var(--mantine-radius-xs)' }}
          data-testid="keel-dashbuild-transform-toggle">
          <Group gap={6} wrap="nowrap">
            <IconChevronRight size={14} aria-hidden style={{ flexShrink: 0, transition: 'transform 120ms', transform: p.open ? 'rotate(90deg)' : undefined }} />
            <Badge size="xs" variant="light" color="gray" radius="sm" style={{ flexShrink: 0 }}>{index + 1}</Badge>
            <Box style={{ minWidth: 0 }}>
              <Text fz="sm" fw={500} truncate="end" td={enabled ? undefined : 'line-through'}>{title}</Text>
              <Text fz="xs" c="dimmed" truncate="end" data-testid="keel-dashbuild-transform-summary">{transformationSummary(value)}</Text>
            </Box>
          </Group>
        </UnstyledButton>
        {step?.issue && enabled ? (
          <Tooltip label={step.issue} multiline w={260}>
            <IconAlertTriangle size={16} color="var(--mantine-color-orange-filled)" aria-label={step.issue} role="img" data-testid="keel-dashbuild-transform-issue" />
          </Tooltip>
        ) : null}
        <Tooltip label={enabled ? t('dashbuild.transform.disable') : t('dashbuild.transform.enable')}>
          <Switch size="xs" checked={enabled} onChange={p.onToggleEnabled} aria-label={t('dashbuild.transform.enabled')} data-testid="keel-dashbuild-transform-enabled" />
        </Tooltip>
        <Tooltip label={t('dashbuild.transform.debug')}>
          <ActionIcon size="sm" variant={p.debug ? 'light' : 'subtle'} onClick={p.onToggleDebug} aria-pressed={p.debug} aria-label={t('dashbuild.transform.debug')}
            data-testid="keel-dashbuild-transform-debug">
            <IconBug size={14} />
          </ActionIcon>
        </Tooltip>
        <ActionIcon size="sm" variant="subtle" onClick={() => p.onMove(-1)} disabled={index === 0} aria-label={t('dashbuild.transform.moveUp')}>
          <IconArrowUp size={14} />
        </ActionIcon>
        <ActionIcon size="sm" variant="subtle" onClick={() => p.onMove(1)} disabled={index === p.count - 1} aria-label={t('dashbuild.transform.moveDown')}>
          <IconArrowDown size={14} />
        </ActionIcon>
        <Menu position="bottom-end" withinPortal>
          <Menu.Target>
            <ActionIcon size="sm" variant="subtle" aria-label={t('dashbuild.transform.more')} data-testid="keel-dashbuild-transform-menu"><IconDots size={14} /></ActionIcon>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Item leftSection={<IconCopy size={14} />} onClick={p.onDuplicate}>{t('dashbuild.duplicate')}</Menu.Item>
            <Menu.Item leftSection={<IconTrash size={14} />} color="red" onClick={p.onRemove} data-testid="keel-dashbuild-transform-remove">{t('dashbuild.remove')}</Menu.Item>
          </Menu.Dropdown>
        </Menu>
      </Group>
      <Collapse expanded={p.open}>
        <Stack gap="xs" px="xs" pb="xs" pt={4} id={`${id}-body`} style={{ borderTop: '1px solid var(--mantine-color-default-border)' }}>
          <Text fz="xs" c="dimmed">{t(`dashexpr.transform.${value.kind}.description`)}</Text>
          <KindEditor value={value} onChange={p.onChange} fields={p.fields} refs={p.refs} hasData={p.hasData} />
        </Stack>
      </Collapse>
      {p.debug ? (
        <Box px="xs" pb="xs" pt={4} style={{ borderTop: '1px solid var(--mantine-color-default-border)' }}>
          <StepDebug step={step} />
        </Box>
      ) : null}
    </Paper>
  )
}
