import { paths, t, useMeta } from '@keel/react'
import { Anchor, Card, SimpleGrid, Stack, Text, Title } from '@mantine/core'
import { Link } from '@tanstack/react-router'

/** Landing page: the entities the caller can navigate to, grouped like the navigation. */
export function Home({ userName, roles }: { userName: string; roles: string[] }) {
  const meta = useMeta()
  return (
    <Stack gap="md" maw={960}>
      <div>
        <Title order={1} fz="xl">
          {t('sample.welcome', { name: userName })}
        </Title>
        <Text fz="sm">{t('sample.signedInRoles', { roles: roles.length ? roles.join(', ') : t('sample.noRoles') })}</Text>
      </div>
      {(meta.data?.navigation ?? []).map((group) => (
        <Stack gap="xs" key={group.group}>
          <Title order={2} fz="sm" tt="uppercase">
            {group.caption ?? group.group}
          </Title>
          <SimpleGrid cols={{ base: 1, sm: 2, md: 3 }} spacing="xs">
            {group.items.map((item) => (
              <Card key={item.entityId} withBorder padding="sm" radius="sm">
                <Anchor component={Link} to={paths.list(item.entityId)} fw={600}>
                  {item.caption}
                </Anchor>
                <Text fz="xs">{item.kind === 'telemetry' ? t('sample.kindTelemetry') : t('sample.kindEntity')}</Text>
              </Card>
            ))}
          </SimpleGrid>
        </Stack>
      ))}
    </Stack>
  )
}
