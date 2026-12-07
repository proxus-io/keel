import { Button, Group, MultiSelect, Paper, SegmentedControl, Select, Stack, TextInput } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { useMeta } from '../api/hooks'
import type { ExplainOperation, ExplainRequest, SecurityMatrix } from '../api/types'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { ProblemAlert } from '../views/common/ProblemAlert'
import { buildExplainRequest, explainOperations } from './explain'
import { ExplainResult } from './ExplainResult'

export interface ExplainPanelProps {
  matrix: SecurityMatrix
  /** Prefilled form (a matrix-cell click or a "Why?" link); explained at once when it names roles and an entity. */
  initial?: Partial<ExplainRequest>
}

/** The Explain form (roles, user, entity, operation, object, member, action) and its result. */
export function ExplainPanel({ matrix, initial }: ExplainPanelProps) {
  const { client } = useKeel()
  const meta = useMeta()
  const [roles, setRoles] = useState<string[]>(initial?.roles ?? [])
  const [userId, setUserId] = useState(initial?.userId ?? '')
  const [entityId, setEntityId] = useState<string | null>(initial?.entityId ?? null)
  const [operation, setOperation] = useState<ExplainOperation>(initial?.operation ?? 'read')
  const [objectId, setObjectId] = useState(initial?.objectId ?? '')
  const [member, setMember] = useState<string | null>(initial?.member ?? null)
  const [actionId, setActionId] = useState<string | null>(initial?.actionId ?? null)
  const draft = buildExplainRequest({ roles, entityId, operation, userId, objectId, member, actionId })
  const [request, setRequest] = useState<ExplainRequest | null>(() =>
    initial?.roles?.length && initial.entityId
      ? buildExplainRequest({ ...initial, roles: initial.roles, entityId: initial.entityId, operation: initial.operation ?? 'read' })
      : null,
  )
  const result = useQuery({
    queryKey: ['keel', 'security', 'explain', request],
    queryFn: ({ signal }) => client.explain(request!, signal),
    enabled: request !== null,
    staleTime: 0,
  })
  const entity = meta.data?.entities.find((e) => e.id === entityId)
  const members = (entity?.members ?? []).map((m) => ({ value: m.name, label: `${m.caption} (${m.name})` }))
  const actions = (entity?.actions ?? []).map((a) => ({ value: a.id, label: a.caption }))
  const pickEntity = (next: string | null) => {
    setEntityId(next)
    setMember(null)
    setActionId(null)
  }
  return (
    <Stack gap="md">
      <Paper withBorder radius="sm" p="md">
        <form
          onSubmit={(e) => {
            e.preventDefault()
            if (draft) setRequest(draft)
          }}
          aria-label={t('security.tabExplain')}
        >
          <Stack gap="sm">
            <Group grow align="flex-start">
              <MultiSelect
                label={t('security.roles')}
                data={matrix.roles}
                value={roles}
                onChange={setRoles}
                searchable
                clearable
                data-testid="keel-explain-roles"
              />
              <Select
                label={t('security.entity')}
                data={matrix.entities.map((e) => ({ value: e.id, label: `${e.caption} (${e.id})` }))}
                value={entityId}
                onChange={pickEntity}
                searchable
                data-testid="keel-explain-entity"
              />
            </Group>
            <SegmentedControl
              aria-label={t('security.operation')}
              data={explainOperations.map((op) => ({ value: op, label: op }))}
              value={operation}
              onChange={(v) => setOperation(v as ExplainOperation)}
              size="xs"
              data-testid="keel-explain-operation"
            />
            <Group grow align="flex-start">
              <TextInput label={t('security.userId')} value={userId} onChange={(e) => setUserId(e.currentTarget.value)} placeholder="00000000-…" />
              <TextInput
                label={t('security.objectId')}
                value={objectId}
                onChange={(e) => setObjectId(e.currentTarget.value)}
                placeholder="00000000-…"
                data-testid="keel-explain-object"
              />
            </Group>
            <Group grow align="flex-start">
              <Select label={t('security.member')} data={members} value={member} onChange={setMember} searchable clearable data-testid="keel-explain-member-select" />
              {operation === 'execute' ? (
                <Select label={t('security.action')} data={actions} value={actionId} onChange={setActionId} searchable data-testid="keel-explain-action" />
              ) : (
                <div />
              )}
            </Group>
            <Group justify="flex-end">
              <Button type="submit" size="xs" disabled={!draft} loading={result.isFetching} data-testid="keel-explain-submit">
                {t('security.explain')}
              </Button>
            </Group>
          </Stack>
        </form>
      </Paper>
      {result.error ? <ProblemAlert error={result.error} /> : null}
      {result.data && request ? <ExplainResult explanation={result.data} userId={request.userId} /> : null}
    </Stack>
  )
}
