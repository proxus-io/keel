import { Alert, Anchor, Badge, Button, Card, Code, Grid, Group, SegmentedControl, Stack, Text, Title } from '@mantine/core'
import { IconExternalLink } from '@tabler/icons-react'
import { Link, useNavigate } from '@tanstack/react-router'
import { areas, featureById, features } from '../catalog/catalog'
import { hasSource } from '../code/sources'
import { CodePanel } from './CodePanel'
import { ComparePanel } from './ComparePanel'
import { DemoFrame, embedUrl } from './DemoFrame'
import { statusColor } from './FeatureTree'
import { useCenterI18n } from './i18n'
import { Markdown } from './Markdown'
import { PersonaBar } from './PersonaBar'
import { featureRoute } from './router'
import { TryThis } from './TryThis'
import { UnderTheHood } from './UnderTheHood'

function Section({ title, children, testId }: { title: string; children: React.ReactNode; testId?: string }) {
  return (
    <Card withBorder padding="sm" data-testid={testId}>
      <Title order={2} fz="md" mb="xs">
        {title}
      </Title>
      {children}
    </Card>
  )
}

export function FeaturePage() {
  const { featureId } = featureRoute.useParams()
  const search = featureRoute.useSearch()
  const navigate = useNavigate()
  const { t, choice } = useCenterI18n()
  const feature = featureById(featureId)
  if (!feature) return <Alert color="red">{t('notFound')}</Alert>
  const persona = search.as && feature.personas.includes(search.as) ? search.as : (feature.personas[0] ?? 'admin')
  const demoIndex = Math.min(search.demo ?? 0, Math.max(feature.demos.length - 1, 0))
  const demo = feature.demos[demoIndex]
  const live = demo && demo.kind !== 'code' && (demo.entity || (demo.kind === 'page' && demo.page)) ? demo : undefined
  const area = areas.find((a) => a.id === feature.area)
  const related = [
    ...(feature.related ?? []),
    ...features.filter((f) => f.id !== feature.id && f.model?.entities?.some((e) => feature.model?.entities?.includes(e))).map((f) => f.id),
  ].filter((id, i, all) => all.indexOf(id) === i && featureById(id))
  const setSearch = (patch: Record<string, unknown>) =>
    void navigate({ to: `/f/${featureId}`, search: (prev: Record<string, unknown>) => ({ ...prev, ...patch }) })
  const fullScreen = live ? embedUrl(live, persona, true) : null
  return (
    <Stack gap="md" data-testid="feature-page" data-feature={feature.id}>
      <div>
        <Group gap="xs" mb={4}>
          <Badge variant="light">{area?.title ?? feature.area}</Badge>
          <Badge color={statusColor[feature.status]} variant="light" data-testid="feature-status">
            {t(feature.status)}
          </Badge>
          <Badge variant="outline" color={feature.priority === 'P1' ? 'yellow' : 'gray'}>
            {feature.priority}
          </Badge>
          <Text fz="xs" c="dimmed">
            since {feature.since}
          </Text>
          {(feature.tags ?? []).map((tag) => (
            <Badge key={tag} size="xs" variant="dot" color="gray">
              {tag}
            </Badge>
          ))}
        </Group>
        <Title order={1} fz={26}>
          {feature.title}
        </Title>
        <Text mt={4}>
          <Markdown text={feature.summary} />
        </Text>
        <Group gap="md" mt={6}>
          {(feature.docs ?? []).map((d) => (
            <Code key={d}>{d}</Code>
          ))}
          {fullScreen ? (
            <Anchor href={fullScreen} target="_blank" fz="sm" data-testid="open-full">
              <Group gap={4}>
                <IconExternalLink size={14} /> {t('openFull')}
              </Group>
            </Anchor>
          ) : null}
        </Group>
      </div>
      <PersonaBar personas={feature.personas} value={persona} onChange={(p) => setSearch({ as: p })} />
      <Stack gap={6}>
        {feature.demos.length > 1 ? (
          <SegmentedControl
            size="xs"
            value={String(demoIndex)}
            onChange={(v) => setSearch({ demo: Number(v) })}
            data={feature.demos.map((d, i) => ({ value: String(i), label: d.label }))}
            data-testid="demo-switch"
          />
        ) : null}
        {live ? <DemoFrame demo={live} persona={persona} reloadKey={choice} /> : <Alert color="gray">{t('noLive')}</Alert>}
      </Stack>
      <Grid gap="md">
        <Grid.Col span={{ base: 12, lg: 7 }}>
          <Section title={t('code')}>
            <CodePanel refs={feature.code} />
          </Section>
        </Grid.Col>
        <Grid.Col span={{ base: 12, lg: 5 }}>
          <Stack gap="md">
            <Section title={t('tryThis')}>
              <TryThis featureId={feature.id} steps={feature.tryThis} />
            </Section>
            {live?.entity ? (
              <Section title={t('underTheHood')}>
                <UnderTheHood persona={persona} entityId={live.entity} />
              </Section>
            ) : null}
          </Stack>
        </Grid.Col>
      </Grid>
      {feature.compare && live ? (
        <Section title={t('compare')} testId="compare-section">
          <ComparePanel demo={live} initial={[feature.compare[0]!, feature.compare[1] ?? feature.compare[0]!]} personas={feature.personas} locale={choice} />
        </Section>
      ) : null}
      {feature.tests?.length ? (
        <Section title={t('tests')}>
          <Stack gap={4}>
            {feature.tests.map((p) => (
              <Code key={p}>{p}</Code>
            ))}
          </Stack>
          {feature.tests.some(hasSource) ? <CodePanel refs={feature.tests.filter(hasSource).map((path) => ({ path }))} testId="tests-panel" /> : null}
        </Section>
      ) : null}
      {related.length ? (
        <Section title={t('related')}>
          <Group gap="xs">
            {related.map((id) => (
              <Button key={id} component={Link} to={`/f/${id}`} variant="light" size="compact-sm">
                {featureById(id)!.title}
              </Button>
            ))}
          </Group>
        </Section>
      ) : null}
    </Stack>
  )
}
