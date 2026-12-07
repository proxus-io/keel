import { brandingTokens, KeelBrand, presetLabel, ThemeMenu, ThemePreview, useBranding, useKeelTheme } from '@keel/react'
import { Alert, Group, SegmentedControl, SimpleGrid, Stack, Text, Title, useMantineColorScheme, type MantineColorScheme } from '@mantine/core'

/**
 * Demo page `/themes` (feature ui.themes): the active preset and color scheme as switches (the same choice as the shell's theme menu,
 * shared by every demo frame), the tenant's branding as applied after sign-in, and a live preview of every preset with that branding.
 */
export function ThemesDemo() {
  const controller = useKeelTheme()
  const branding = useBranding().data
  const { colorScheme, setColorScheme } = useMantineColorScheme()
  if (!controller) return <Alert color="red">No KeelThemeProvider.</Alert>
  const forced = controller.resolved.forceColorScheme
  const tokens = brandingTokens(branding)
  return (
    <Stack gap="md" p="xs" data-demo-page="themes">
      <Group justify="space-between" wrap="nowrap">
        <Title order={4}>Themes and branding</Title>
        <ThemeMenu />
      </Group>
      <Group gap="lg" align="flex-end">
        <Stack gap={4}>
          <Text fz="xs" fw={600}>
            Preset ({controller.userPreset ? 'your choice' : 'tenant / app default'})
          </Text>
          <SegmentedControl
            value={controller.presetId}
            onChange={controller.setPreset}
            data={controller.presets.map((p) => ({ value: p.id, label: presetLabel(p) }))}
            data-testid="demo-theme-presets"
          />
        </Stack>
        <Stack gap={4}>
          <Text fz="xs" fw={600}>
            Color scheme{forced ? ` (forced ${forced} by the preset)` : ''}
          </Text>
          <SegmentedControl
            value={forced ?? colorScheme}
            onChange={(v) => setColorScheme(v as MantineColorScheme)}
            disabled={!!forced}
            data={['light', 'dark', 'auto']}
            data-testid="demo-theme-scheme"
          />
        </Stack>
      </Group>
      <Group gap="sm" data-testid="demo-theme-branding">
        <Text fz="sm">This tenant's branding:</Text>
        <KeelBrand fallback={<Text fz="sm" c="dimmed">none (application defaults)</Text>} />
        <Text fz="sm" c="dimmed">
          {[tokens.primaryColor, tokens.radius, tokens.font, tokens.theme && `default preset ${tokens.theme}`].filter(Boolean).join(' · ')}
        </Text>
      </Group>
      <SimpleGrid cols={{ base: 1, sm: 2 }} spacing="md">
        {controller.presets.map((p) => (
          <Stack key={p.id} gap={4} data-testid={`demo-theme-preview-${p.id}`}>
            <Text fz="xs" fw={600}>
              {presetLabel(p)}
              {p.id === controller.presetId ? ' (active)' : ''}
            </Text>
            <ThemePreview presetId={p.id} tokens={tokens} />
          </Stack>
        ))}
      </SimpleGrid>
    </Stack>
  )
}
