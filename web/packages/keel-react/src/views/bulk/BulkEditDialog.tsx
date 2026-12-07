import { ActionIcon, Alert, Button, Checkbox, Group, Modal, MultiSelect, Radio, SegmentedControl, Stack, Text, TextInput } from '@mantine/core'
import { IconTrash } from '@tabler/icons-react'
import { useQueryClient } from '@tanstack/react-query'
import { useState } from 'react'
import type { BulkMode, BulkResult } from '../../api/bulkTypes'
import type { Criteria } from '../../api/criteriaTypes'
import { invalidateEntity } from '../../api/hooks'
import type { EntityMeta } from '../../api/types'
import { useKeel } from '../../context'
import { formatNumber } from '../../format'
import { t } from '../../i18n/i18n'
import { ProblemAlert } from '../common/ProblemAlert'
import { bulkMembers, bulkRequest, canClear, canSend, newField, type BulkDraft, type BulkField } from './bulkModel'
import { BulkResultView } from './BulkResultView'

export interface BulkEditDialogProps {
  entity: EntityMeta
  op: 'edit' | 'delete'
  /** Keys of the selected (loaded) rows. */
  selectedIds: readonly string[]
  /** The list's current filter: offered as "all rows matching the filter" (null: the whole list). */
  filter: Criteria | null
  /** Rows matching the filter, when the list knows it. */
  total?: number
  onClose: () => void
  /** After a committed change (the list refreshes; the caller usually clears its selection). */
  onDone?: () => void
}

const n = (value: number) => formatNumber(value, 'int64')

/**
 * Bulk edit (or delete) of the selected rows, or of every row matching the list's filter: pick the members to change (only the ones
 * the server marks bulk-editable, with the registry's editors), a value or "clear", a reason and the mode, then preview (dry run) or
 * apply. Every row is still checked by the server like a single save; the result lists the rows that were not changed.
 */
export function BulkEditDialog({ entity, op, selectedIds, filter, total, onClose, onDone }: BulkEditDialogProps) {
  const { client, registry } = useKeel()
  const queryClient = useQueryClient()
  const members = bulkMembers(entity)
  const [scope, setScope] = useState<'selected' | 'all'>(selectedIds.length > 0 ? 'selected' : 'all')
  const [fields, setFields] = useState<BulkField[]>([])
  const [mode, setMode] = useState<BulkMode>('allOrNothing')
  const [reason, setReason] = useState('')
  const [busy, setBusy] = useState(false)
  const [result, setResult] = useState<BulkResult | null>(null)
  const [error, setError] = useState<unknown>(null)
  const draft: BulkDraft = { op, scope, ids: selectedIds, filter, fields, mode, reason }
  const ready = canSend(draft) && !busy

  const chooseMembers = (names: string[]) => {
    setResult(null)
    setFields((prev) => names.flatMap((name) => {
      const existing = prev.find((f) => f.member === name)
      if (existing) return [existing]
      const member = members.find((m) => m.name === name)
      return member ? [newField(member)] : []
    }))
  }
  const update = (name: string, change: Partial<BulkField>) => {
    setResult(null)
    setFields((prev) => prev.map((f) => (f.member === name ? { ...f, ...change } : f)))
  }

  const send = async (dryRun: boolean) => {
    const request = bulkRequest(entity, draft, dryRun)
    setBusy(true)
    setError(null)
    try {
      const outcome = await client.bulk(entity.id, request)
      setResult(outcome)
      if (outcome.status === 'committed') {
        await invalidateEntity(queryClient, entity.id)
        onDone?.()
      }
    } catch (e) {
      setError(e)
    } finally {
      setBusy(false)
    }
  }

  const title = t(op === 'delete' ? 'bulk.deleteTitle' : 'bulk.title', { entity: entity.caption })
  return (
    <Modal opened onClose={onClose} title={title} size="lg" data-testid="keel-bulk-dialog">
      <Stack gap="sm">
        <Radio.Group value={scope} onChange={(v) => setScope(v === 'all' ? 'all' : 'selected')} label={t('bulk.scope')} data-testid="keel-bulk-scope">
          <Stack gap={4} mt={4}>
            <Radio value="selected" disabled={selectedIds.length === 0} label={t('bulk.scopeSelected', { count: n(selectedIds.length) })} data-testid="keel-bulk-scope-selected" />
            <Radio
              value="all"
              label={total !== undefined ? t('bulk.scopeAllCount', { count: n(total) }) : t('bulk.scopeAll')}
              data-testid="keel-bulk-scope-all"
            />
          </Stack>
        </Radio.Group>
        {op === 'edit' ? (
          <>
            <MultiSelect
              label={t('bulk.members')}
              placeholder={t('bulk.membersPlaceholder')}
              data={members.map((m) => ({ value: m.name, label: m.caption }))}
              value={fields.map((f) => f.member)}
              onChange={chooseMembers}
              searchable
              data-testid="keel-bulk-members"
            />
            {members.length === 0 ? <Text fz="sm" c="dimmed">{t('bulk.noMembers')}</Text> : null}
            {fields.map((f) => {
              const member = members.find((m) => m.name === f.member)
              const Editor = member ? registry.editorFor(member) : null
              if (!member || !Editor) return null
              return (
                <Group key={f.member} align="flex-end" gap="xs" wrap="nowrap" data-testid={`keel-bulk-field-${f.member}`}>
                  <div style={{ flex: 1 }}>
                    <Editor
                      entity={entity}
                      member={member}
                      id={`keel-bulk-${entity.name}-${member.name}`}
                      label={member.caption}
                      value={f.value}
                      onChange={(v) => update(f.member, { value: v as BulkField['value'] })}
                      readOnly={f.clear}
                      required={member.required}
                      object={null}
                    />
                  </div>
                  {canClear(member) ? (
                    <Checkbox
                      label={t('bulk.clear')}
                      checked={f.clear}
                      onChange={(e) => update(f.member, { clear: e.currentTarget.checked })}
                      mb={8}
                      data-testid={`keel-bulk-clear-${f.member}`}
                    />
                  ) : null}
                  <ActionIcon variant="subtle" color="gray" mb={4} aria-label={t('bulk.remove', { member: member.caption })}
                    onClick={() => chooseMembers(fields.filter((x) => x.member !== f.member).map((x) => x.member))}>
                    <IconTrash size={14} />
                  </ActionIcon>
                </Group>
              )
            })}
          </>
        ) : (
          <Alert color="red" variant="light">{t('bulk.deleteWarning')}</Alert>
        )}
        <TextInput label={t('bulk.reason')} value={reason} maxLength={500} onChange={(e) => setReason(e.currentTarget.value)} data-testid="keel-bulk-reason" />
        <Stack gap={4}>
          <Text fz="sm" fw={500}>{t('bulk.mode')}</Text>
          <SegmentedControl
            value={mode}
            onChange={(v) => { setResult(null); setMode(v === 'validOnly' ? 'validOnly' : 'allOrNothing') }}
            data={[{ value: 'allOrNothing', label: t('bulk.modeAllOrNothing') }, { value: 'validOnly', label: t('bulk.modeValidOnly') }]}
            data-testid="keel-bulk-mode"
          />
          <Text fz="xs" c="dimmed">{t(mode === 'validOnly' ? 'bulk.modeValidOnlyHint' : 'bulk.modeAllOrNothingHint')}</Text>
        </Stack>
        {error ? <ProblemAlert error={error} /> : null}
        {result ? <BulkResultView entity={entity} result={result} /> : null}
        <Group justify="flex-end" gap="xs">
          <Button variant="default" onClick={onClose} data-testid="keel-bulk-close">{t('common.close')}</Button>
          <Button variant="light" disabled={!ready} onClick={() => void send(true)} data-testid="keel-bulk-preview">{t('bulk.preview')}</Button>
          <Button color={op === 'delete' ? 'red' : undefined} disabled={!ready || result?.status === 'committed'} loading={busy}
            onClick={() => void send(false)} data-testid="keel-bulk-apply">
            {t(op === 'delete' ? 'bulk.applyDelete' : 'bulk.apply')}
          </Button>
        </Group>
      </Stack>
    </Modal>
  )
}
