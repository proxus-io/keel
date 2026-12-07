import { createDefaultRegistry, registerViewOverrides, type OverrideModules } from '@keel/react'
import { CopyLinkAction } from './actions/CopyLinkAction'
import { SkuEditor } from './editors/SkuEditor'
import { EntityIds } from './generated/keel.g'

/**
 * The app's component registry: framework defaults + custom editors + slot contributions + view overrides. Overrides
 * are collected at BUILD time by Vite's import.meta.glob: "overrides/<ViewId>.tsx" overrides the view with that id
 * (e.g. Product.DetailView).
 */
export const createAppRegistry = () => {
  const registry = createDefaultRegistry()
    .registerEditor({ alias: 'sku' }, SkuEditor)
    .registerSlot('actionBar', CopyLinkAction, { entityId: EntityIds.Product })
  const overrides = import.meta.glob('./overrides/**/*.tsx', { eager: true }) as OverrideModules
  registerViewOverrides(registry, overrides)
  return registry
}
