import { ThemeMenu } from '@keel/react'
import { AppShell, Badge, Burger, Group, ScrollArea, SegmentedControl, Text, Tooltip, UnstyledButton } from '@mantine/core'
import { useDisclosure } from '@mantine/hooks'
import { Spotlight, spotlight, type SpotlightActionData } from '@mantine/spotlight'
import { IconSchool, IconSearch } from '@tabler/icons-react'
import { useQuery } from '@tanstack/react-query'
import { Link, Outlet, useNavigate } from '@tanstack/react-router'
import { features } from '../catalog/catalog'
import { haystack } from '../catalog/search'
import { apiOrigin } from '../config'
import { FeatureTree } from './FeatureTree'
import { useCenterI18n, type LocaleChoice } from './i18n'

const useBackend = () =>
  useQuery({
    queryKey: ['health'],
    queryFn: async () => (await fetch(`${apiOrigin}/health`)).ok,
    refetchInterval: 15_000,
    retry: false,
  })

export function CenterLayout() {
  const [opened, { toggle, close }] = useDisclosure()
  const { t, choice, setChoice } = useCenterI18n()
  const navigate = useNavigate()
  const backend = useBackend()
  const actions: SpotlightActionData[] = features.map((f) => ({
    id: f.id,
    label: f.title,
    description: `${f.id} · ${f.summary.replace(/[*`]/g, '')}`,
    keywords: haystack(f),
    onClick: () => void navigate({ to: `/f/${f.id}` }),
  }))
  return (
    <AppShell header={{ height: 52 }} navbar={{ width: 290, breakpoint: 'sm', collapsed: { mobile: !opened } }} padding="md">
      <AppShell.Header>
        <Group h="100%" px="md" justify="space-between" wrap="nowrap">
          <Group gap="xs" wrap="nowrap">
            <Burger opened={opened} onClick={toggle} hiddenFrom="sm" size="sm" aria-label="Toggle navigation" />
            <Link to="/" style={{ color: 'inherit', textDecoration: 'none' }}>
              <Group gap={6} wrap="nowrap">
                <IconSchool size={22} aria-hidden />
                <Text fw={700}>{t('brand')}</Text>
              </Group>
            </Link>
          </Group>
          <UnstyledButton onClick={() => spotlight.open()} data-testid="search-open" aria-label={t('search')}>
            <Group gap={6} px="sm" py={4} style={{ border: '1px solid var(--mantine-color-default-border)', borderRadius: 6, minWidth: 260 }}>
              <IconSearch size={14} aria-hidden />
              <Text fz="sm" c="dimmed" style={{ flex: 1 }}>
                {t('search')}
              </Text>
              <Text fz="xs" c="dimmed">
                Ctrl K
              </Text>
            </Group>
          </UnstyledButton>
          <Group gap="xs" wrap="nowrap">
            <Tooltip label={apiOrigin}>
              <Badge color={backend.data ? 'teal' : 'red'} variant="light" data-testid="backend-status">
                {backend.data ? t('backendOnline') : t('backendOffline')}
              </Badge>
            </Tooltip>
            <SegmentedControl
              size="xs"
              aria-label={t('language')}
              value={choice}
              onChange={(v) => setChoice(v as LocaleChoice)}
              data={[
                { value: 'auto', label: 'Auto' },
                { value: 'en', label: 'EN' },
                { value: 'tr', label: 'TR' },
              ]}
            />
            <ThemeMenu />
          </Group>
        </Group>
      </AppShell.Header>
      <AppShell.Navbar p="xs">
        <AppShell.Section grow component={ScrollArea}>
          <FeatureTree onNavigate={close} />
        </AppShell.Section>
      </AppShell.Navbar>
      <AppShell.Main>
        <Outlet />
      </AppShell.Main>
      <Spotlight actions={actions} nothingFound="—" highlightQuery limit={12} searchProps={{ placeholder: t('search') }} shortcut={['mod + K']} />
    </AppShell>
  )
}
