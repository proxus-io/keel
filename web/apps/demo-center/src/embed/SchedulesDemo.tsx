import { closeScheduleDialog, openScheduleDialog, alarmsDraft, ScheduleDialogHost, ScheduleTable, useRunSchedule, useScheduleInfo, useSchedules, errorMessage } from '@keel/react'
import { Alert, Badge, Button, Code, Group, Paper, ScrollArea, Stack, Table, Text, Title } from '@mantine/core'
import { useQuery } from '@tanstack/react-query'
import { useState } from 'react'
import { personaFromPath, personaToken } from '../auth/personas'
import { apiOrigin } from '../config'
import { emlText, parseEml } from './emlModel'

interface MailItem {
  name: string
  size: number
  createdAt: string
  subject: string
  to: string
}

const demoFetch = async (path: string, persona: string): Promise<Response> => {
  const token = await personaToken(persona)
  const response = await fetch(`${apiOrigin}/api/demo${path}`, { headers: { Authorization: `Bearer ${token}` } })
  if (!response.ok) throw new Error(`${response.status} ${response.statusText}`)
  return response
}

/** The Development pickup directory: every e-mail the host "sent" as an .eml file (newest first), and one opened. */
function Mailbox({ persona }: { persona: string }) {
  const [open, setOpen] = useState<string | null>(null)
  const list = useQuery({
    queryKey: ['demo', 'mails'],
    queryFn: async () => (await (await demoFetch('/mails', persona)).json()) as MailItem[],
    refetchInterval: 10_000,
    retry: false,
  })
  const mail = useQuery({
    queryKey: ['demo', 'mail', open],
    queryFn: async () => parseEml(await (await demoFetch(`/mails/${encodeURIComponent(open!)}`, persona)).text()),
    enabled: open !== null,
    retry: false,
  })
  if (list.error) return <Alert color="yellow" data-testid="schedules-mailbox-off">Pickup mailbox not available ({errorMessage(list.error)}).</Alert>
  return (
    <Stack gap="xs" data-testid="schedules-mailbox">
      <Text fz="sm" c="dimmed">Development only: the host writes e-mails to <Code>Keel:Mail:PickupDirectory</Code> instead of an SMTP server.</Text>
      {(list.data ?? []).length === 0 ? <Text fz="sm" c="dimmed" data-testid="schedules-mailbox-empty">No e-mails yet. Press “Run now”.</Text> : (
        <Table striped highlightOnHover verticalSpacing={4}>
          <Table.Tbody>
            {(list.data ?? []).map((m) => (
              <Table.Tr key={m.name} onClick={() => setOpen(m.name)} style={{ cursor: 'pointer' }} data-testid="schedules-mail" data-selected={open === m.name}>
                <Table.Td><Text fz="sm" fw={open === m.name ? 600 : 400}>{m.subject}</Text></Table.Td>
                <Table.Td><Text fz="xs" c="dimmed">{m.to}</Text></Table.Td>
                <Table.Td><Text fz="xs" c="dimmed">{new Date(m.createdAt).toLocaleString()}</Text></Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      )}
      {mail.data ? (
        <Paper withBorder p="sm" data-testid="schedules-mail-view">
          <Text fw={600} fz="sm">{mail.data.subject}</Text>
          <Text fz="xs" c="dimmed">From {mail.data.from} · To {mail.data.to}</Text>
          <ScrollArea.Autosize mah={260} mt="xs">
            <Text fz="sm" style={{ whiteSpace: 'pre-wrap' }}>{emlText(mail.data)}</Text>
          </ScrollArea.Autosize>
          <Group gap={4} mt="xs">
            {mail.data.parts.filter((p) => p.fileName).map((p) => <Badge key={p.fileName} variant="light" data-testid="schedules-mail-attachment">{p.fileName}</Badge>)}
          </Group>
        </Paper>
      ) : null}
    </Stack>
  )
}

/**
 * Demo page `/schedules` (feature integration.schedules): the persona's schedules and subscriptions (the seeded weekday export of the
 * admin), "Run now" of the first schedule, a button that subscribes to critical alarms, and the Development mailbox.
 */
export function SchedulesDemo() {
  const persona = personaFromPath(window.location.pathname) ?? 'admin'
  const info = useScheduleInfo()
  const mine = useSchedules('mine', info.isSuccess)
  const run = useRunSchedule()
  const [result, setResult] = useState<string | null>(null)
  const first = mine.data?.items.find((s) => s.kind === 'report') ?? mine.data?.items[0]
  if (info.error) return <Alert color="yellow" data-demo-page="schedules" data-testid="schedules-off">Schedules are not available: {errorMessage(info.error)}</Alert>
  return (
    <Stack gap="md" p="xs" data-demo-page="schedules" data-testid="schedules-demo">
      <Group justify="space-between">
        <Title order={4}>My schedules and subscriptions</Title>
        <Group gap="xs">
          <Button size="xs" variant="default" disabled={!info.data?.canCreate}
            onClick={() => { closeScheduleDialog(); openScheduleDialog(alarmsDraft('critical')) }} data-testid="schedules-subscribe-alarms">
            Notify me about critical alarms
          </Button>
          <Button size="xs" disabled={!first || !info.data?.canCreate} loading={run.isPending} data-testid="schedules-run-now"
            onClick={() => first && run.mutate(first.id, {
              onSuccess: (r) => setResult(`${first.name}: ${r.status}${r.message ? ` – ${r.message}` : ''} (${r.notifications} notification(s))`),
              onError: (e) => setResult(errorMessage(e)),
            })}>
            Run now{first ? `: ${first.name}` : ''}
          </Button>
        </Group>
      </Group>
      {result ? <Alert color="blue" variant="light" data-testid="schedules-run-result">{result}</Alert> : null}
      <ScheduleTable scope="mine" />
      <Title order={5}>Mailbox</Title>
      <Mailbox persona={persona} />
      <ScheduleDialogHost />
    </Stack>
  )
}
