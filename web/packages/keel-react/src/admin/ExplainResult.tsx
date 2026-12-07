import { Accordion, Alert, Badge, Button, Code, Group, Paper, Stack, Table, Text, Title } from '@mantine/core'
import { useState } from 'react'
import { useMeta } from '../api/hooks'
import type { CrudOperation, ExplainResponse, RoleContribution } from '../api/types'
import { useKeel } from '../context'
import { t, type MessageKey } from '../i18n/i18n'
import { paths } from '../shell/paths'
import { ViewAsDialog } from './ViewAsDialog'

const yesNo = (value: boolean | null | undefined) => (value ? t('common.yes') : t('common.no'))
const ops = (list: readonly CrudOperation[]) => (list.length > 0 ? list.join(', ') : '—')
const json = (value: unknown) => JSON.stringify(value, null, 2)
const resultColor = { allowed: 'green', conditional: 'yellow', denied: 'red' } as const

function Contribution({ c }: { c: RoleContribution }) {
  return (
    <Accordion.Item value={c.role}>
      <Accordion.Control>
        <Group gap="xs">
          <Text fw={600} fz="sm">
            {c.role}
          </Text>
          {c.administrative ? (
            <Badge size="xs" color="grape" variant="light">
              {t('security.administrative')}
            </Badge>
          ) : null}
        </Group>
      </Accordion.Control>
      <Accordion.Panel>
        <Stack gap={4} fz="sm">
          <Text fz="sm">{t('security.policy', { policy: `${c.policy} (${ops(c.policyGrants)})` })}</Text>
          <Text fz="sm">{t('security.typeAllow', { ops: ops(c.typeAllow) })}</Text>
          <Text fz="sm" c={c.typeDeny.length > 0 ? 'red.7' : undefined}>
            {t('security.typeDeny', { ops: ops(c.typeDeny) })}
          </Text>
          {c.objectRules.map((rule) => (
            <Stack key={rule.index} gap={2}>
              <Text fz="sm" c={rule.deny ? 'red.7' : undefined}>
                {t('security.objectRule', { index: rule.index, kind: t(rule.deny ? 'security.denyKind' : 'security.allowKind'), ops: ops(rule.operations) })}
              </Text>
              <Code block>{json(rule.criteria)}</Code>
            </Stack>
          ))}
          {c.memberRules.map((rule, i) => (
            <Text key={i} fz="sm" c={rule.deny ? 'red.7' : undefined} data-testid="keel-explain-member-rule">
              {t('security.memberRule', { kind: t(rule.deny ? 'security.denyKind' : 'security.allowKind'), ops: ops(rule.operations), members: rule.members.join(', ') })}
            </Text>
          ))}
          {c.action ? (
            <Text fz="sm" c={c.action.denied ? 'red.7' : undefined}>
              {t('security.action')}: {c.action.denied ? t('security.denyKind') : c.action.allowed ? t('security.allowKind') : '—'}
            </Text>
          ) : null}
          {c.objectRules.length === 0 && c.memberRules.length === 0 && c.typeAllow.length === 0 && c.typeDeny.length === 0 && !c.administrative ? (
            <Text fz="sm" c="dimmed">
              {t('security.noRules')}
            </Text>
          ) : null}
        </Stack>
      </Accordion.Panel>
    </Accordion.Item>
  )
}

/** One explanation: decision, member / action verdicts, role contributions, merged predicate and SQL, RLS, object probe, view-as. */
export function ExplainResult({ explanation: x, userId }: { explanation: ExplainResponse; userId?: string }) {
  const meta = useMeta()
  const { client } = useKeel()
  const [viewAs, setViewAs] = useState(false)
  const canViewAs = !!meta.data?.securityTools?.viewAs && client.supportsViewAs && x.roles.known.length > 0
  return (
    <Stack gap="sm" data-testid="keel-explain-result">
      <Alert
        color={resultColor[x.decision.result]}
        variant="light"
        title={t('security.decision', { result: t(`security.result.${x.decision.result}` as MessageKey) })}
        data-testid="keel-explain-decision"
        data-code={x.decision.code}
      >
        <Stack gap={4}>
          <Group gap="xs">
            <Code>{x.decision.code}</Code>
            {x.decision.roles.map((role) => (
              <Badge key={role} size="xs" variant="outline">
                {role}
              </Badge>
            ))}
          </Group>
          <Text fz="sm">{x.decision.detail}</Text>
        </Stack>
      </Alert>
      {x.roles.unknown.length > 0 ? (
        <Alert color="orange" variant="light">
          {t('security.unknownRoles', { roles: x.roles.unknown.join(', ') })}
        </Alert>
      ) : null}
      {x.member ? (
        <Paper withBorder p="sm" radius="sm" data-testid="keel-explain-member">
          <Text fz="sm" fw={600}>
            {t('security.memberResult', { member: x.member.name, read: yesNo(x.member.readable), write: yesNo(x.member.writable) })}
          </Text>
          {x.member.reasons.length > 0 ? <Text fz="sm">{t('security.reasons', { reasons: x.member.reasons.join(', ') })}</Text> : null}
        </Paper>
      ) : null}
      {x.action ? (
        <Paper withBorder p="sm" radius="sm" data-testid="keel-explain-action-result">
          <Text fz="sm" fw={600}>
            {t('security.actionResult', { action: x.action.caption, result: yesNo(x.action.allowed), code: x.action.code })}
          </Text>
          {x.action.targetCriteria !== null ? <Code block>{json(x.action.targetCriteria)}</Code> : null}
        </Paper>
      ) : null}
      {x.contributions.length > 0 ? (
        <div>
          <Title order={5} mb={4}>
            {t('security.contributions')}
          </Title>
          <Accordion multiple variant="contained" defaultValue={x.decision.roles}>
            {x.contributions.map((c) => (
              <Contribution key={c.role} c={c} />
            ))}
          </Accordion>
        </div>
      ) : null}
      {x.merged ? (
        <Stack gap={4}>
          <Title order={5}>{t('security.merged')}</Title>
          <Code block data-testid="keel-explain-criteria">
            {json(x.merged.criteria)}
          </Code>
          {x.merged.sql ? (
            <>
              <Title order={6}>{t('security.sql')}</Title>
              <Code block data-testid="keel-explain-sql">
                {x.merged.sql}
              </Code>
              <Table withTableBorder fz="xs" data-testid="keel-explain-parameters">
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th>{t('security.parameter')}</Table.Th>
                    <Table.Th>{t('security.type')}</Table.Th>
                    <Table.Th>{t('security.source')}</Table.Th>
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {x.merged.parameters.map((p) => (
                    <Table.Tr key={p.name}>
                      <Table.Td ff="monospace">{p.name}</Table.Td>
                      <Table.Td>{p.type}</Table.Td>
                      <Table.Td ff="monospace">{p.source}</Table.Td>
                    </Table.Tr>
                  ))}
                </Table.Tbody>
              </Table>
            </>
          ) : null}
        </Stack>
      ) : null}
      {x.rls ? (
        <Alert color="gray" variant="light" title={t('security.rls')}>
          <Text fz="sm" ff="monospace">
            {x.rls.table} · {x.rls.policy}
          </Text>
          <Text fz="sm">{x.rls.note}</Text>
        </Alert>
      ) : null}
      {x.object ? (
        <Paper withBorder p="sm" radius="sm" data-testid="keel-explain-object-result">
          <Title order={5} mb={4}>
            {t('security.object')}
          </Title>
          {x.object.found ? (
            <Table fz="sm">
              <Table.Tbody>
                {(['readable', 'writable', 'deletable'] as const).map((flag) => (
                  <Table.Tr key={flag}>
                    <Table.Td>{t(`security.${flag}`)}</Table.Td>
                    <Table.Td data-testid={`keel-explain-object-${flag}`}>{yesNo(x.object![flag])}</Table.Td>
                  </Table.Tr>
                ))}
                {(x.object.rules ?? []).map((rule) => (
                  <Table.Tr key={`${rule.role}:${rule.index}`}>
                    <Table.Td>{t('security.ruleMatches', { role: rule.role, index: rule.index })}</Table.Td>
                    <Table.Td>{yesNo(rule.matches)}</Table.Td>
                  </Table.Tr>
                ))}
                {x.object.targetCriteria != null ? (
                  <Table.Tr>
                    <Table.Td>{t('security.targetCriteria')}</Table.Td>
                    <Table.Td>{yesNo(x.object.targetCriteria)}</Table.Td>
                  </Table.Tr>
                ) : null}
              </Table.Tbody>
            </Table>
          ) : (
            <Text fz="sm" c="dimmed">
              {t('security.objectNotFound')}
            </Text>
          )}
        </Paper>
      ) : null}
      {canViewAs ? (
        <Group>
          <Button variant="light" color="orange" size="xs" onClick={() => setViewAs(true)} data-testid="keel-view-as-open">
            {t('security.viewAs')}
          </Button>
          <ViewAsDialog opened={viewAs} onClose={() => setViewAs(false)} roles={x.roles.known} userId={userId} landing={paths.list(x.entity.id)} />
        </Group>
      ) : null}
    </Stack>
  )
}
