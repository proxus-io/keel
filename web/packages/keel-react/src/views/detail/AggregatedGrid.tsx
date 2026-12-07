import { ActionIcon, Button, Group, Paper, Table, Text, Title, VisuallyHidden } from '@mantine/core'
import { IconPlus, IconTrash } from '@tabler/icons-react'
import { Controller, useFieldArray, type Control } from 'react-hook-form'
import type { EntityMeta, MemberMeta, Row } from '../../api/types'
import { useKeel } from '../../context'
import { formatValue } from '../../format'
import { isEditable } from '../../model'
import { LINE_ID, toLineValues, type LineValues } from '../../schema/collections'
import type { AggregatedPart } from './useAggregated'
import { t } from '../../i18n/i18n'

/** Form shape seen by the grid: each aggregated collection's lines under its name. */
export type LinesFormValues = Record<string, LineValues[]>

export interface AggregatedGridProps {
  owner: EntityMeta
  part: AggregatedPart
  control: Control<LinesFormValues>
  /** Loaded lines (calculated values, reference display texts, per-line permissions). */
  originals: readonly Row[]
  /** The owner cannot be changed: no editing, adding or removing. */
  readOnly: boolean
  /** Server errors about a whole line (`Lines[i]`), by line index. */
  rowErrors?: Record<number, string[]>
}

const isNumeric = (m: MemberMeta) => m.dataType === 'int32' || m.dataType === 'int64' || m.dataType === 'decimal' || m.dataType === 'double'

const minWidth = (m: MemberMeta): number => {
  if (m.reference) return 240
  switch (m.dataType) {
    case 'boolean':
      return 80
    case 'int32':
    case 'int64':
    case 'decimal':
    case 'double':
      return 130
    case 'date':
    case 'enum':
      return 150
    case 'dateTime':
      return 190
    default:
      return 200
  }
}

/**
 * Inline editable grid of an aggregated collection inside the owner's form (react-hook-form field array): one row per line,
 * the element's editors per cell, calculated values read-only, Add row / Remove row. Changes are part of the owner's dirty
 * state and are saved with it in one request.
 */
export function AggregatedGrid({ owner, part, control, originals, readOnly, rowErrors }: AggregatedGridProps) {
  const { registry } = useKeel()
  const { collection, element, members } = part
  const name = collection.name
  const { fields, append, remove } = useFieldArray({ control, name, keyName: '_key' })
  const key = element.key ?? 'Id'
  const byId = new Map(originals.map((row) => [String(row[key]), row]))
  const canAdd = !readOnly && element.operations.create
  const titleId = `keel-${owner.name}-${name}-title`

  return (
    <Paper withBorder radius="sm" p="md" data-testid="keel-lines" data-collection={name}>
      <Group justify="space-between" mb="xs">
        <Title order={2} fz="md" fw={650} id={titleId}>
          {collection.caption}
        </Title>
        {canAdd ? (
          <Button size="xs" variant="default" leftSection={<IconPlus size={14} />} data-testid="keel-line-add"
            onClick={() => append(toLineValues(element, members, null))}>
            {t('detail.addRow')}
          </Button>
        ) : null}
      </Group>
      <Table.ScrollContainer minWidth={members.reduce((sum, m) => sum + minWidth(m), 60)}>
        <Table className="keel-lines" aria-labelledby={titleId} withRowBorders verticalSpacing={4}>
          <Table.Thead>
            <Table.Tr>
              {members.map((m) => (
                <Table.Th key={m.id} style={{ minWidth: minWidth(m) }} ta={m.dataType === 'boolean' ? 'center' : undefined}>
                  {m.caption}
                </Table.Th>
              ))}
              <Table.Th style={{ width: 48 }}>
                <VisuallyHidden>{t('detail.remove')}</VisuallyHidden>
              </Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {fields.length === 0 ? (
              <Table.Tr>
                <Table.Td colSpan={members.length + 1}>
                  <Text fz="sm" c="dimmed">
                    No {collection.caption.toLowerCase()}.
                  </Text>
                </Table.Td>
              </Table.Tr>
            ) : null}
            {fields.map((field, index) => {
              const id = (field as unknown as LineValues)[LINE_ID]
              const original = id ? (byId.get(id) ?? null) : null
              const canRemove = !readOnly && (!original || element.operations.delete)
              const errors = rowErrors?.[index] ?? []
              return [
                <Table.Tr key={field._key} data-testid="keel-line" data-index={index} data-line-id={id ?? undefined}>
                  {members.map((m) => {
                    const cellReadOnly = readOnly || !(original ? isEditable(element, m, 'edit', original) : isEditable(element, m, 'create'))
                    if (m.calculated) {
                      return (
                        <Table.Td key={m.id} className="keel-lines-calculated" ta={isNumeric(m) ? 'right' : undefined} data-member={m.name}>
                          {original ? formatValue(original[m.name], m.dataType, m, original) : '—'}
                        </Table.Td>
                      )
                    }
                    const Editor = registry.editorFor(m)
                    return (
                      <Table.Td key={m.id} data-member={m.name} ta={m.dataType === 'boolean' ? 'center' : undefined}>
                        {Editor ? (
                          <Controller
                            control={control}
                            name={`${name}.${index}.${m.name}`}
                            render={({ field: f, fieldState }) => (
                              <Editor
                                entity={element}
                                member={m}
                                id={`keel-${owner.name}-${name}-${index}-${m.name}`}
                                label={t('detail.rowLabel', { caption: m.caption, row: index + 1 })}
                                hideLabel
                                value={f.value}
                                onChange={(v) => f.onChange(v)}
                                onBlur={f.onBlur}
                                readOnly={cellReadOnly}
                                required={m.required || (!m.nullable && m.dataType !== 'boolean' && m.dataType !== 'string')}
                                error={fieldState.error?.message}
                                object={original}
                              />
                            )}
                          />
                        ) : (
                          <Text fz="sm" c="red">
                            No editor registered for {m.dataType}
                          </Text>
                        )}
                      </Table.Td>
                    )
                  })}
                  <Table.Td>
                    {canRemove ? (
                      <ActionIcon variant="subtle" color="red" aria-label={`Remove row ${index + 1}`} data-testid="keel-line-remove"
                        onClick={() => remove(index)}>
                        <IconTrash size={16} />
                      </ActionIcon>
                    ) : null}
                  </Table.Td>
                </Table.Tr>,
                errors.length > 0 ? (
                  <Table.Tr key={`${field._key}:error`} data-testid="keel-line-error" data-index={index}>
                    <Table.Td colSpan={members.length + 1}>
                      <Text fz="xs" c="red" role="alert">
                        Row {index + 1}: {errors.join(' ')}
                      </Text>
                    </Table.Td>
                  </Table.Tr>
                ) : null,
              ]
            })}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Paper>
  )
}
