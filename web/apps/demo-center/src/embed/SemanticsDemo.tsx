import { Alert, Code, Group, Loader, ScrollArea, SegmentedControl, Stack, Text, Title } from '@mantine/core'
import { useEffect, useState } from 'react'
import { personaFromPath, personaToken } from '../auth/personas'
import { apiOrigin } from '../config'

type View = 'object' | 'context' | 'shacl' | 'skos' | 'ttl'

// Seeded rows of the demo model (ProductSeed.ProductId(1), EmployeeSeed.EmployeeId(1)).
const samples: Record<string, string> = {
  'Demo.Product': '7a200000-0000-4000-8000-000000000001',
  'Demo.Employee': 'e0000000-0000-4000-8000-000000000001',
}

const request = (view: View, entity: string): { url: string; accept: string } => {
  switch (view) {
    case 'object':
      return { url: `${apiOrigin}/api/data/${entity}/${samples[entity]}`, accept: 'application/ld+json' }
    case 'context':
      return { url: `${apiOrigin}/api/semantic/context`, accept: 'application/ld+json' }
    default:
      return { url: `${apiOrigin}/api/demo/semantic/${view}`, accept: 'text/turtle' }
  }
}

/**
 * Demo page `/semantics` (feature model.semantics): the frame persona's linked data. "Object" asks the ordinary object GET for
 * `application/ld+json`, "@context" is `/api/semantic/context` (both trimmed to what the persona may read); SHACL, SKOS and Turtle are
 * the schema exports of `keel emit shacl|skos|ttl` (the whole model, no data).
 */
export function SemanticsDemo() {
  const persona = personaFromPath(window.location.pathname) ?? 'admin'
  const [view, setView] = useState<View>('object')
  const [entity, setEntity] = useState('Demo.Product')
  const [result, setResult] = useState<{ status: number; type: string; text: string } | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let cancelled = false
    setResult(null)
    setError(null)
    const { url, accept } = request(view, entity)
    personaToken(persona)
      .then((token) => fetch(url, { headers: { Authorization: `Bearer ${token}`, Accept: accept } }))
      .then(async (r) => {
        const raw = await r.text()
        const type = r.headers.get('content-type')?.split(';')[0] ?? ''
        let text = raw
        if (type.endsWith('json') && raw) {
          try {
            text = JSON.stringify(JSON.parse(raw), null, 2)
          } catch {
            // show the body as received
          }
        }
        if (!cancelled) setResult({ status: r.status, type, text })
      })
      .catch((e: unknown) => !cancelled && setError(e instanceof Error ? e.message : String(e)))
    return () => {
      cancelled = true
    }
  }, [persona, view, entity])

  return (
    <Stack gap="sm" p="xs" data-demo-page="semantics" data-testid="semantics-demo">
      <Group justify="space-between">
        <Title order={4}>Linked data</Title>
        <Text fz="xs" c="dimmed">
          as {persona}
        </Text>
      </Group>
      <Group gap="md">
        <SegmentedControl
          value={view}
          onChange={(v) => setView(v as View)}
          data={[
            { value: 'object', label: 'Object (JSON-LD)' },
            { value: 'context', label: '@context' },
            { value: 'shacl', label: 'SHACL' },
            { value: 'skos', label: 'SKOS' },
            { value: 'ttl', label: 'Turtle' },
          ]}
          data-testid="semantics-view"
        />
        {view === 'object' && (
          <SegmentedControl value={entity} onChange={setEntity} data={Object.keys(samples)} data-testid="semantics-entity" />
        )}
      </Group>
      <Text fz="xs" c="dimmed" data-testid="semantics-request">
        GET {request(view, entity).url.replace(apiOrigin, '')} · Accept: {request(view, entity).accept}
      </Text>
      {error && (
        <Alert color="red" data-testid="semantics-error">
          {error}
        </Alert>
      )}
      {!result && !error && <Loader size="sm" />}
      {result && (
        <>
          <Text fz="xs" data-testid="semantics-status">
            {result.status} · {result.type || 'no content type'}
          </Text>
          <ScrollArea h={600} type="auto">
            <Code block data-testid="semantics-output">
              {result.text}
            </Code>
          </ScrollArea>
        </>
      )}
    </Stack>
  )
}
