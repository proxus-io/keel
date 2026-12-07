import { Alert, Group, Loader, MultiSelect, Stack, Tabs, Title } from '@mantine/core'
import { IconShieldLock } from '@tabler/icons-react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { useSearch } from '@tanstack/react-router'
import { useState } from 'react'
import { KeelApiError } from '../api/client'
import { useMeta } from '../api/hooks'
import type { ExplainRequest, SecurityMatrixCell } from '../api/types'
import { useKeel } from '../context'
import { t } from '../i18n/i18n'
import { ProblemAlert, ViewProblem } from '../views/common/ProblemAlert'
import { ExplainPanel } from './ExplainPanel'
import { MatrixTable } from './MatrixTable'
import { parseSecuritySearch, requestFromCell } from './explain'

/**
 * The permission debugger (route `/_keel/security`, administrators with the security tools on): the role matrix and Explain. Others get
 * the same not-found answer as an unknown page; the server answers them 403 regardless.
 */
export function SecurityPage() {
  const meta = useMeta()
  const { client } = useKeel()
  const search = parseSecuritySearch(useSearch({ strict: false }) as Record<string, unknown>)
  const [tab, setTab] = useState<string>(search.tab ?? 'matrix')
  const [combine, setCombine] = useState<string[]>([])
  const [initial, setInitial] = useState<{ key: number; request: Partial<ExplainRequest> }>(() => ({
    key: 0,
    request: search.entity ? { entityId: search.entity, objectId: search.object, roles: [] } : {},
  }))
  const allowed = !!meta.data?.administrative && !!meta.data.securityTools
  const matrix = useQuery({
    queryKey: ['keel', 'security', 'matrix', combine],
    queryFn: ({ signal }) => client.securityMatrix(combine, signal),
    enabled: allowed,
    placeholderData: keepPreviousData,
  })
  if (meta.isLoading) return <Loader size="sm" m="xl" aria-label={t('common.loading')} />
  if (meta.error) return <ViewProblem error={meta.error} />
  if (!allowed) return <ViewProblem error={new KeelApiError(404, { detail: t('error.notFound') }, 'Not found')} />
  const pick = (cell: SecurityMatrixCell) => {
    setInitial((current) => ({ key: current.key + 1, request: requestFromCell(cell) }))
    setTab('explain')
  }
  return (
    <Stack gap="md" data-testid="keel-security-page">
      <Group gap="xs">
        <IconShieldLock size={22} aria-hidden />
        <Title order={3}>{t('security.title')}</Title>
      </Group>
      {matrix.error ? <ProblemAlert error={matrix.error} /> : null}
      {!matrix.data ? (
        matrix.isLoading ? <Loader size="sm" aria-label={t('common.loading')} /> : null
      ) : (
        <Tabs value={tab} onChange={(v) => setTab(v ?? 'matrix')} keepMounted={false}>
          <Tabs.List>
            <Tabs.Tab value="matrix" data-testid="keel-security-tab-matrix">
              {t('security.tabMatrix')}
            </Tabs.Tab>
            <Tabs.Tab value="explain" data-testid="keel-security-tab-explain">
              {t('security.tabExplain')}
            </Tabs.Tab>
          </Tabs.List>
          <Tabs.Panel value="matrix" pt="sm">
            <Stack gap="sm">
              <MultiSelect
                label={t('security.combine')}
                placeholder={t('security.combinePlaceholder')}
                data={matrix.data.roles}
                value={combine}
                onChange={setCombine}
                clearable
                searchable
                maw={520}
                data-testid="keel-security-combine"
              />
              {matrix.data.combined && matrix.data.combined.unknown.length > 0 ? (
                <Alert color="orange" variant="light">
                  {t('security.unknownRoles', { roles: matrix.data.combined.unknown.join(', ') })}
                </Alert>
              ) : null}
              <MatrixTable matrix={matrix.data} onPick={pick} />
            </Stack>
          </Tabs.Panel>
          <Tabs.Panel value="explain" pt="sm">
            <ExplainPanel key={initial.key} matrix={matrix.data} initial={initial.request} />
          </Tabs.Panel>
        </Tabs>
      )}
    </Stack>
  )
}
