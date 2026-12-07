import { Button, Center, Paper, Stack, Text, Title } from '@mantine/core'
import { IconLogin } from '@tabler/icons-react'

export function LoginScreen({ onSignIn, error }: { onSignIn: () => void; error?: string | null }) {
  return (
    <Center mih="100dvh" p="md">
      <Paper withBorder p="xl" radius="md" maw={420} w="100%">
        <Stack gap="md">
          <div>
            <Title order={1} fz="xl">
              Keel Sample
            </Title>
            <Text fz="sm">Model-driven screens rendered from /api/meta. Sign in with your Keycloak account.</Text>
          </div>
          {error ? (
            <Text fz="sm" c="red.8" role="alert">
              {error}
            </Text>
          ) : null}
          <Button size="sm" leftSection={<IconLogin size={16} />} onClick={onSignIn}>
            Sign in with Keycloak
          </Button>
        </Stack>
      </Paper>
    </Center>
  )
}
