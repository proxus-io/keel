import { Alert, Box, Button, Code, Group, Loader, Modal, Paper, ScrollArea, Stack, Tabs, Text } from '@mantine/core'
import { useDebouncedValue, useElementSize } from '@mantine/hooks'
import { IconCode } from '@tabler/icons-react'
import { Component, useState, type ReactNode } from 'react'
import { errorMessage } from '../../../api/client'
import { t } from '../../../i18n/i18n'
import { useDashboardQuery } from '../../api/hooks'
import type { DashboardDoc, DashboardWidget } from '../../model/doc'
import type { DashboardQueryRequest, DashboardQueryResponse } from '../../model/wire'
import { processResults } from '../../data/pipeline'
import { withEnumCaptions } from '../../data/enumCaptions'
import { useMeta } from '../../../api/hooks'
import { getWidget } from '../../registry'
import { previewRequest, widgetResults } from '../model/preview'

const PREVIEW_HEIGHT = 240
const QUERY_DEBOUNCE_MS = 300

class PreviewBoundary extends Component<{ children: ReactNode; resetKey: string }, { error: Error | null; key: string }> {
  state: { error: Error | null; key: string } = { error: null, key: this.props.resetKey }
  static getDerivedStateFromError(error: Error) {
    return { error }
  }
  static getDerivedStateFromProps(props: { resetKey: string }, state: { key: string }) {
    return props.resetKey !== state.key ? { error: null, key: props.resetKey } : null
  }
  render() {
    if (this.state.error) return <Alert color="red" variant="light" title={t('dashbuild.preview.crashed')}>{this.state.error.message}</Alert>
    return this.props.children
  }
}

/** Live preview of the selected widget (its registered renderer fed by the query endpoint) and the query inspector. */
export function PanelPreview({ doc, id, widget, contextId, firstIds }: {
  doc: DashboardDoc
  id: string
  widget: DashboardWidget
  contextId: string | null
  firstIds: Readonly<Record<string, string>>
}) {
  const { ref, width } = useElementSize()
  const request = width > 0 ? previewRequest(doc, id, widget, width, contextId, firstIds) : null
  // Debounce the serialized request (stable string), so typing in the editor runs one query after a pause.
  const [debouncedText] = useDebouncedValue(request ? JSON.stringify(request) : '', QUERY_DEBOUNCE_MS)
  const debounced = debouncedText ? (JSON.parse(debouncedText) as DashboardQueryRequest) : null
  const query = useDashboardQuery(debounced)
  const meta = useMeta().data
  const [inspect, setInspect] = useState(false)
  const definition = getWidget(widget.type)
  const results = widget.queries?.length ? processResults(widget, withEnumCaptions(widgetResults(query.data, id, widget), meta)).results : []
  const time = query.data?.time ?? { from: doc.time.from, to: doc.time.to ?? 'now', zone: doc.time.zone ?? 'business' }
  return (
    <Stack gap={4}>
      <Group justify="space-between">
        <Text fz="xs" fw={600} c="dimmed" tt="uppercase">{t('dashbuild.preview')}</Text>
        <Group gap={6}>
          {query.isFetching ? <Loader size={12} aria-label={t('common.loading')} /> : null}
          <Button size="compact-xs" variant="subtle" leftSection={<IconCode size={12} />} onClick={() => setInspect(true)} disabled={!debounced}
            data-testid="keel-dashbuild-inspect">
            {t('dashbuild.inspector')}
          </Button>
        </Group>
      </Group>
      <Paper withBorder radius="sm" p={0} ref={ref} h={PREVIEW_HEIGHT} style={{ overflow: 'hidden' }} data-testid="keel-dashbuild-preview">
        {query.error ? (
          <Alert color="red" variant="light" m="xs">{errorMessage(query.error)}</Alert>
        ) : !definition ? (
          <Stack align="center" justify="center" h="100%" gap={4} p="md">
            <Text fz="sm" c="dimmed" ta="center">{t('dashbuild.preview.noRenderer', { type: widget.type })}</Text>
          </Stack>
        ) : width > 0 ? (
          <PreviewBoundary resetKey={JSON.stringify(widget)}>
            <definition.Component id={id} widget={widget} results={results} time={time} width={width} height={PREVIEW_HEIGHT} editing />
          </PreviewBoundary>
        ) : null}
      </Paper>
      <QueryInspector opened={inspect} onClose={() => setInspect(false)} request={debounced} response={query.data} error={query.error} />
    </Stack>
  )
}

/** Request and response JSON of the preview (what the server ran as the caller, and what it answered). */
export function QueryInspector({ opened, onClose, request, response, error }: {
  opened: boolean
  onClose: () => void
  request: DashboardQueryRequest | null
  response: DashboardQueryResponse | undefined
  error: unknown
}) {
  const statuses = response?.results.map((r) => `${r.ref}: ${r.status}`).join(' · ')
  return (
    <Modal opened={opened} onClose={onClose} title={t('dashbuild.inspector')} size="xl" data-testid="keel-dashbuild-inspector">
      <Tabs defaultValue="request">
        <Tabs.List>
          <Tabs.Tab value="request">{t('dashbuild.inspector.request')}</Tabs.Tab>
          <Tabs.Tab value="response">{t('dashbuild.inspector.response')}</Tabs.Tab>
        </Tabs.List>
        <Box pt="sm">
          <Tabs.Panel value="request">
            <ScrollArea.Autosize mah="60vh"><Code block>{JSON.stringify(request, null, 2)}</Code></ScrollArea.Autosize>
          </Tabs.Panel>
          <Tabs.Panel value="response">
            {statuses ? <Text fz="xs" c="dimmed" mb={4}>{statuses}</Text> : null}
            {error ? <Alert color="red" variant="light" mb="xs">{errorMessage(error)}</Alert> : null}
            <ScrollArea.Autosize mah="60vh"><Code block>{JSON.stringify(response ?? null, null, 2)}</Code></ScrollArea.Autosize>
          </Tabs.Panel>
        </Box>
      </Tabs>
    </Modal>
  )
}
