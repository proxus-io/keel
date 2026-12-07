import { Box, Group, Loader, Overlay, Text } from '@mantine/core'
import { useEffect, useRef, useState } from 'react'
import type { DemoSpec } from '../catalog/types'

/** The iframe URL of a demo for `persona`: /embed/<persona>/<entity>[/<id>|/new][?view=..&live=1], or /embed/<persona><page> for pages. */
export const embedUrl = (demo: DemoSpec, persona: string, shell = false): string | null => {
  const page = demo.kind === 'page' && demo.page?.startsWith('/') ? demo.page : null
  if (!demo.entity && !page) return null
  const path = demo.kind === 'detail' && demo.id ? `/${demo.id}` : demo.kind === 'create' ? '/new' : ''
  // A page may carry its own query (e.g. `?settings=server`): the demo's parameters are added to it.
  const [pagePath, pageQuery] = page ? [page.split('?')[0]!, page.split('?')[1] ?? ''] : [null, '']
  const search = new URLSearchParams(pageQuery)
  if (demo.view) search.set('view', demo.view)
  if (demo.live) search.set('live', '1')
  if (shell) search.set('shell', '1')
  const query = search.toString()
  const target = pagePath ?? `/${encodeURIComponent(demo.entity!)}${path}`
  return `/embed/${persona}${target}${query ? `?${query}` : ''}`
}

/** One live demo frame; shows a spinner until the frame reports body[data-demo-ready]. */
export function DemoFrame({ demo, persona, height, testId, reloadKey }: { demo: DemoSpec; persona: string; height?: number; testId?: string; reloadKey?: string }) {
  const ref = useRef<HTMLIFrameElement>(null)
  const [ready, setReady] = useState(false)
  const src = embedUrl(demo, persona)
  useEffect(() => {
    setReady(false)
    const onMessage = (e: MessageEvent) => {
      if (e.source === ref.current?.contentWindow && (e.data as { type?: string })?.type === 'keel-demo-ready') setReady(true)
    }
    window.addEventListener('message', onMessage)
    // Never block the frame for long: a demo that does not report readiness becomes usable after 10 s anyway.
    const timer = setTimeout(() => setReady(true), 10_000)
    return () => {
      window.removeEventListener('message', onMessage)
      clearTimeout(timer)
    }
  }, [src, reloadKey])
  if (!src) return null
  return (
    <Box pos="relative">
      <iframe
        key={`${src}|${reloadKey ?? ''}`}
        ref={ref}
        src={src}
        title={`${demo.label} as ${persona}`}
        className="demo-frame"
        style={{ height: height ?? demo.height ?? 600 }}
        data-testid={testId ?? 'demo-frame'}
        data-persona={persona}
      />
      {!ready ? (
        <Overlay color="var(--mantine-color-body)" backgroundOpacity={0.6} blur={1} radius="sm">
          <Group justify="center" h="100%">
            <Loader size="sm" />
            <Text fz="sm" c="dimmed">
              {persona}
            </Text>
          </Group>
        </Overlay>
      ) : null}
    </Box>
  )
}
