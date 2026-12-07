import { Badge, Card, Code, Group, SimpleGrid, Stack, Text, Title } from '@mantine/core'
import { Link } from '@tanstack/react-router'
import { areas, features, featuresOf, tour, whatsNew } from '../catalog/catalog'
import { statusColor } from './FeatureTree'
import { useCenterI18n } from './i18n'
import { Markdown } from './Markdown'

export function Home() {
  const { t } = useCenterI18n()
  const ready = features.filter((f) => f.status === 'ready').length
  return (
    <Stack gap="lg" maw={1200} data-testid="home">
      <div>
        <Title order={1}>{t('brand')}</Title>
        <Text c="dimmed">
          Every Keel feature as a live, role-aware demo next to the code that runs it. {ready}/{features.length} {t('features')} {t('ready')}.
        </Text>
      </div>
      <section>
        <Title order={2} fz="lg" mb="xs">
          {t('startHere')}
        </Title>
        <SimpleGrid cols={{ base: 1, sm: 2, lg: 4 }}>
          {tour().map((f, i) => (
            <Card key={f.id} withBorder component={Link} to={`/f/${f.id}`} padding="sm" data-testid={`tour-${f.id}`}>
              <Text fz="xs" c="dimmed">
                {i + 1}. {areas.find((a) => a.id === f.area)?.title}
              </Text>
              <Text fw={600}>{f.title}</Text>
              <Text fz="sm" c="dimmed" lineClamp={3}>
                <Markdown text={f.summary} />
              </Text>
            </Card>
          ))}
        </SimpleGrid>
      </section>
      <section>
        <Title order={2} fz="lg" mb="xs">
          {t('areas')}
        </Title>
        <SimpleGrid cols={{ base: 1, sm: 2, lg: 4 }}>
          {areas.map((a) => {
            const items = featuresOf(a.id)
            const first = items[0]
            return (
              <Card key={a.id} withBorder padding="sm" component={Link} to={first ? `/f/${first.id}` : '/'}>
                <Group justify="space-between">
                  <Text fw={600}>{a.title}</Text>
                  <Badge variant="light">
                    {items.filter((f) => f.status === 'ready').length}/{items.length}
                  </Badge>
                </Group>
                <Text fz="sm" c="dimmed">
                  {a.summary}
                </Text>
              </Card>
            )
          })}
        </SimpleGrid>
      </section>
      <SimpleGrid cols={{ base: 1, md: 2 }}>
        <section>
          <Title order={2} fz="lg" mb="xs">
            {t('whatsNew')}
          </Title>
          <Stack gap={4}>
            {whatsNew().map((f) => (
              <Group key={f.id} gap="xs" wrap="nowrap">
                <Text fz="xs" c="dimmed" w={80}>
                  {f.updated ?? f.since}
                </Text>
                <Badge size="xs" color={statusColor[f.status]} variant="dot">
                  {f.area}
                </Badge>
                <Text fz="sm" component={Link} to={`/f/${f.id}`} c="inherit">
                  {f.title}
                </Text>
              </Group>
            ))}
          </Stack>
        </section>
        <section>
          <Title order={2} fz="lg" mb="xs">
            {t('runIt')}
          </Title>
          <Code block>{`scripts/demo-stack.sh up        # keel_demo: roles, migrations, seed
ASPNETCORE_ENVIRONMENT=Development dotnet run --project samples/DemoCenter.Host   # API :5090
cd web && npm run dev:demo      # UI :5174`}</Code>
        </section>
      </SimpleGrid>
    </Stack>
  )
}
