import { ColorInput, ColorSwatch, Popover, SimpleGrid, Stack, UnstyledButton } from '@mantine/core'
import { t } from '../../../i18n/i18n'

export const COLOR_TOKENS = ['green', 'teal', 'blue', 'cyan', 'violet', 'grape', 'pink', 'red', 'orange', 'yellow', 'lime', 'gray']

/** CSS color of a theme token ("green", "red.6") or a CSS color as is. */
export const cssColor = (color: string): string => {
  const [name, shade] = color.split('.')
  return COLOR_TOKENS.includes(name ?? '') ? `var(--mantine-color-${name}-${shade ?? '6'})` : color
}

/** A theme color (swatches) or any CSS color. */
export function ColorField({ value, onChange, label }: { value: string | undefined; onChange: (color: string) => void; label?: string }) {
  return (
    <Popover position="bottom-start" withinPortal shadow="md">
      <Popover.Target>
        <UnstyledButton aria-label={label ?? t('dashbuild.field.color')} data-testid="keel-dashbuild-color">
          <ColorSwatch color={cssColor(value ?? 'gray')} size={22} />
        </UnstyledButton>
      </Popover.Target>
      <Popover.Dropdown>
        <Stack gap="xs">
          <SimpleGrid cols={6} spacing={4}>
            {COLOR_TOKENS.map((c) => (
              <ColorSwatch key={c} component="button" type="button" color={cssColor(c)} size={22} onClick={() => onChange(c)} aria-label={c}
                style={{ cursor: 'pointer', outline: value === c ? '2px solid var(--mantine-color-text)' : undefined }} />
            ))}
          </SimpleGrid>
          <ColorInput size="xs" value={value && !COLOR_TOKENS.includes(value.split('.')[0] ?? '') ? value : ''} onChange={(c) => c && onChange(c)}
            placeholder="#22aa66" aria-label={t('dashbuild.field.customColor')} />
        </Stack>
      </Popover.Dropdown>
    </Popover>
  )
}
