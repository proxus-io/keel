import {
  Accordion,
  ActionIcon,
  Alert,
  Anchor,
  Avatar,
  Badge,
  Breadcrumbs,
  Button,
  Card,
  Checkbox,
  Code,
  Group,
  Loader,
  Menu,
  MultiSelect,
  NavLink,
  NumberInput,
  Paper,
  Progress,
  Radio,
  SegmentedControl,
  Select,
  SimpleGrid,
  Stack,
  Stepper,
  Switch,
  Table,
  Tabs,
  Text,
  Textarea,
  TextInput,
  Title,
  Tooltip,
} from '@mantine/core'
import { DateInput, DatePicker } from '@mantine/dates'
import { IconAlertTriangle, IconCheck, IconDots, IconInfoCircle, IconPencil, IconPlus, IconSearch, IconTrash, IconX } from '@tabler/icons-react'
import type { ReactNode } from 'react'

const variants = ['filled', 'default', 'light', 'subtle', 'outline', 'transparent'] as const

function Section({ title, children }: { title: string; children: ReactNode }) {
  return (
    <Paper withBorder p="md" data-gallery-section={title}>
      <Stack gap="sm">
        <Text fz="xs" fw={600} c="dimmed">
          {title}
        </Text>
        {children}
      </Stack>
    </Paper>
  )
}

/** Every Mantine control Keel uses, in its rest / disabled / error / selected states (gallery, dev only). */
export function ControlsPage() {
  return (
    <Stack p="md" gap="md" data-gallery="controls">
      <Group justify="space-between">
        <Title order={3}>Controls</Title>
        <Breadcrumbs>
          <Anchor href="#home">Home</Anchor>
          <Anchor href="#inventory">Inventory</Anchor>
          <Text>Products</Text>
        </Breadcrumbs>
      </Group>
      <SimpleGrid cols={{ base: 1, lg: 2 }} spacing="md">
        <Section title="Buttons (variants)">
          {variants.map((v) => (
            <Group key={v} gap="xs">
              <Button variant={v}>{v}</Button>
              <Button variant={v} leftSection={<IconPlus size={16} />}>
                New
              </Button>
              <Button variant={v} disabled>
                Disabled
              </Button>
              <ActionIcon variant={v} aria-label="Edit">
                <IconPencil size={16} />
              </ActionIcon>
            </Group>
          ))}
          <Group gap="xs">
            <Button color="red">Delete</Button>
            <Button variant="light" color="red" leftSection={<IconTrash size={16} />}>
              Delete
            </Button>
            <Button loading>Saving</Button>
          </Group>
        </Section>
        <Section title="Button sizes (as written in views: compact-xs, xs, sm, md, lg)">
          <Group gap="xs" align="center">
            <Button size="compact-xs" variant="default">
              compact-xs
            </Button>
            <Button size="xs">xs</Button>
            <Button size="sm">sm</Button>
            <Button size="md">md</Button>
            <Button size="lg">lg</Button>
          </Group>
          <Group gap="xs" align="center">
            <ActionIcon size="xs" variant="default" aria-label="xs">
              <IconDots size={14} />
            </ActionIcon>
            <ActionIcon size="sm" variant="default" aria-label="sm">
              <IconDots size={16} />
            </ActionIcon>
            <ActionIcon size="md" variant="default" aria-label="md">
              <IconDots size={16} />
            </ActionIcon>
            <ActionIcon size="lg" variant="default" aria-label="lg">
              <IconDots size={20} />
            </ActionIcon>
            <TextInput size="xs" placeholder="Input xs" w={140} />
            <Select size="xs" data={['Active', 'Draft']} defaultValue="Active" w={120} />
            <SegmentedControl size="xs" data={['Day', 'Week', 'Month']} />
          </Group>
        </Section>
        <Section title="Inputs">
          <SimpleGrid cols={2} spacing="sm">
            <TextInput label="Name" placeholder="Product name" withAsterisk description="Shown in lists and lookups." />
            <TextInput label="Search" placeholder="Search…" leftSection={<IconSearch size={16} />} />
            <TextInput label="SKU" defaultValue="SKU 1" error="SKU must be unique." />
            <TextInput label="Disabled" defaultValue="Read-only value" disabled />
            <NumberInput label="Price" defaultValue={12.5} decimalScale={2} />
            <Select label="Status" data={['Draft', 'Active', 'Discontinued']} defaultValue="Active" />
            <MultiSelect label="Tags" data={['Bolt', 'Metric', 'Steel']} defaultValue={['Bolt', 'Steel']} />
            <DateInput label="Released on" placeholder="Pick a date" />
          </SimpleGrid>
          <Textarea label="Notes" placeholder="Notes" autosize minRows={2} />
        </Section>
        <Section title="Selection controls">
          <Group gap="lg">
            <Checkbox label="Unchecked" />
            <Checkbox label="Checked" defaultChecked />
            <Checkbox label="Mixed" indeterminate />
            <Checkbox label="Disabled" disabled />
          </Group>
          <Radio.Group defaultValue="b">
            <Group gap="lg">
              <Radio value="a" label="Option A" />
              <Radio value="b" label="Option B" />
              <Radio value="c" label="Disabled" disabled />
            </Group>
          </Radio.Group>
          <Group gap="lg">
            <Switch label="Off" />
            <Switch label="On" defaultChecked />
            <Switch label="Disabled" disabled />
          </Group>
          <Group gap="sm">
            <SegmentedControl data={['List', 'Board', 'Calendar']} />
          </Group>
        </Section>
        <Section title="Tabs, navigation, menu, tooltip">
          <Tabs defaultValue="general">
            <Tabs.List>
              <Tabs.Tab value="general">General</Tabs.Tab>
              <Tabs.Tab value="stock">Stock</Tabs.Tab>
              <Tabs.Tab value="history">History</Tabs.Tab>
              <Tabs.Tab value="disabled" disabled>
                Disabled
              </Tabs.Tab>
            </Tabs.List>
          </Tabs>
          <Group align="flex-start" gap="lg" mih={230}>
            <Stack gap={2} w={200}>
              <NavLink label="Products" active />
              <NavLink label="Categories" />
              <NavLink label="Warehouses" />
            </Stack>
            <Menu opened withinPortal={false} position="bottom-start" width={200} hideDetached={false}>
              <Menu.Target>
                <Button variant="default" rightSection={<IconDots size={16} />}>
                  Actions
                </Button>
              </Menu.Target>
              <Menu.Dropdown>
                <Menu.Label>Product</Menu.Label>
                <Menu.Item leftSection={<IconPencil size={16} />}>Edit</Menu.Item>
                <Menu.Item leftSection={<IconPlus size={16} />}>Duplicate</Menu.Item>
                <Menu.Item disabled>Archive</Menu.Item>
                <Menu.Divider />
                <Menu.Item color="red" leftSection={<IconTrash size={16} />}>
                  Delete
                </Menu.Item>
              </Menu.Dropdown>
            </Menu>
            <Tooltip label="Refresh the list" opened withinPortal={false} position="bottom" hideDetached={false}>
              <ActionIcon variant="default" aria-label="Refresh">
                <IconCheck size={16} />
              </ActionIcon>
            </Tooltip>
          </Group>
        </Section>
        <Section title="Message bars and badges">
          <Alert title="Information" icon={<IconInfoCircle size={20} />}>
            Saved filters are shared with your team.
          </Alert>
          <Alert color="green" title="Saved" icon={<IconCheck size={20} />}>
            The product was saved.
          </Alert>
          <Alert color="yellow" title="Unsaved changes" icon={<IconAlertTriangle size={20} />}>
            Another user changed this record.
          </Alert>
          <Alert color="red" title="Could not save" icon={<IconX size={20} />}>
            SKU must be unique.
          </Alert>
          <Group gap="xs">
            <Badge>Filled</Badge>
            <Badge variant="light">Tint</Badge>
            <Badge variant="outline">Outline</Badge>
            <Badge size="xs" variant="light" color="green">
              Active
            </Badge>
            <Badge size="sm" variant="light" color="gray">
              Draft
            </Badge>
            <Badge variant="light" color="red">
              Discontinued
            </Badge>
            <Avatar size="sm" radius="xl">
              VA
            </Avatar>
            <Loader size="sm" />
          </Group>
        </Section>
        <Section title="Typography">
          <Title order={1}>Title 1 (h1)</Title>
          <Title order={2}>Title 2 (h2)</Title>
          <Title order={3}>Subtitle (h3)</Title>
          <Title order={4}>Subtitle 2 (h4)</Title>
          <Text>Body text (md) — the default text of views.</Text>
          <Text fz="sm">Body text (sm)</Text>
          <Text fz="xs" c="dimmed">
            Caption (xs, dimmed)
          </Text>
          <Text>
            Inline <Code>code</Code> and a <Anchor href="#link">link</Anchor>.
          </Text>
        </Section>
        <Section title="Card, accordion, progress, stepper">
          <Card withBorder>
            <Text fw={600}>Card title</Text>
            <Text fz="sm" c="dimmed">
              Supporting text of the card.
            </Text>
          </Card>
          <Accordion defaultValue="a">
            <Accordion.Item value="a">
              <Accordion.Control>Columns</Accordion.Control>
              <Accordion.Panel>Name, SKU, Price</Accordion.Panel>
            </Accordion.Item>
            <Accordion.Item value="b">
              <Accordion.Control>Filters</Accordion.Control>
              <Accordion.Panel>None</Accordion.Panel>
            </Accordion.Item>
          </Accordion>
          <Progress value={45} />
          <Stepper active={1} size="sm">
            <Stepper.Step label="Upload" description="CSV or Excel" />
            <Stepper.Step label="Map" description="Columns" />
            <Stepper.Step label="Import" description="Rows" />
          </Stepper>
        </Section>
        <Section title="Date picker and table">
          <Group align="flex-start" gap="lg">
            <DatePicker defaultValue="2026-12-09" defaultDate="2026-12-01" />
            <Table striped={false} highlightOnHover withTableBorder w={260}>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Role</Table.Th>
                  <Table.Th>Read</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                <Table.Tr>
                  <Table.Td>Manager</Table.Td>
                  <Table.Td>Allow</Table.Td>
                </Table.Tr>
                <Table.Tr>
                  <Table.Td>Viewer</Table.Td>
                  <Table.Td>Deny</Table.Td>
                </Table.Tr>
              </Table.Tbody>
            </Table>
          </Group>
        </Section>
      </SimpleGrid>
    </Stack>
  )
}
