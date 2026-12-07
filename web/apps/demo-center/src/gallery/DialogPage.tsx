import { Button, Drawer, Group, Modal, Stack, Text, TextInput } from '@mantine/core'
import { Notification } from '@mantine/core'

/** Gallery page with an open dialog, a drawer and toasts (static, for screenshots). */
export function DialogPage() {
  const drawer = new URLSearchParams(window.location.search).get('drawer') === '1'
  return (
    <Stack p="md" gap="md" maw={420}>
      <Notification title="Saved" color="green" withCloseButton={false}>
        Product SKU-1000 was saved.
      </Notification>
      <Notification title="Could not delete" color="red" withCloseButton={false}>
        The product is used by 3 purchase orders.
      </Notification>
      <Notification title="Import running" withCloseButton={false}>
        120 of 400 rows imported.
      </Notification>
      <Modal opened={!drawer} onClose={() => {}} title="Delete product?" centered>
        <Stack gap="md">
          <Text>Hex bolt M8 1 and its stock movements will be deleted. This cannot be undone.</Text>
          <TextInput label="Reason" placeholder="Why is it deleted?" />
          <Group justify="flex-end" gap="xs">
            <Button variant="default">Cancel</Button>
            <Button color="red">Delete</Button>
          </Group>
        </Stack>
      </Modal>
      <Drawer opened={drawer} onClose={() => {}} title="Filters" position="right">
        <Stack gap="md">
          <TextInput label="Name contains" />
          <Group justify="flex-end" gap="xs">
            <Button variant="default">Reset</Button>
            <Button>Apply</Button>
          </Group>
        </Stack>
      </Drawer>
    </Stack>
  )
}
