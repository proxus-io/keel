import { CodeHighlight } from '@mantine/code-highlight'
import { Alert, Group, Loader, Text } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { personaToken } from '../auth/personas'
import { config } from '../config'
import { useCenterI18n } from './i18n'

const fetchEntityMeta = async (persona: string, entityId: string): Promise<unknown> => {
  const token = await personaToken(persona)
  const r = await fetch(`${config.apiBaseUrl}/meta`, { headers: { Authorization: `Bearer ${token}` } })
  if (!r.ok) throw new Error(`HTTP ${r.status}`)
  const meta = (await r.json()) as { entities: { id: string }[] }
  return meta.entities.find((e) => e.id === entityId) ?? { note: `${entityId} is not in this persona's meta (no access).` }
}

/** The /api/meta fragment of the demo's entity as the persona sees it: member trimming, operations, actions. */
export function UnderTheHood({ persona, entityId }: { persona: string; entityId: string }) {
  const { t } = useCenterI18n()
  const query = useQuery({ queryKey: ['meta', persona, entityId], queryFn: () => fetchEntityMeta(persona, entityId) })
  return (
    <div data-testid="under-the-hood">
      <Group gap={6} mb={6}>
        <Text fz="sm">{t('metaFor')}</Text>
        <Text fz="sm" fw={700}>
          {persona}
        </Text>
      </Group>
      {query.isLoading ? <Loader size="sm" /> : null}
      {query.error ? <Alert color="red">{String(query.error)}</Alert> : null}
      {query.data ? (
        <CodeHighlight code={JSON.stringify(query.data, null, 2)} language="json" withExpandButton maxCollapsedHeight={260} withBorder radius="sm" />
      ) : null}
    </div>
  )
}
