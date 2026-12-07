import { registerPaletteCommands } from '@keel/react'

/**
 * The Demo Center's own palette commands (the `registerPaletteCommands` extension point): shown in the shell's Ctrl+K palette of every
 * embedded demo. The outer catalog keeps its own search (a separate document, so there is one Ctrl+K handler per page).
 */
export const registerDemoPaletteCommands = (): (() => void) =>
  registerPaletteCommands(({ navigate }) => [
    {
      id: 'demo:themes',
      label: 'Themes demo',
      description: 'Theme presets, color scheme and branding',
      group: 'Demo Center',
      keywords: ['theme', 'branding', 'fluent'],
      run: () => navigate('/themes'),
    },
  ])
