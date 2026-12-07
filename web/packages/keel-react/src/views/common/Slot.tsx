import { useKeel } from '../../context'
import type { SlotName, SlotProps } from '../../registry/registry'

/** Renders every component registered for a slot (global ones and those registered for `entity`). */
export function Slot({ name, ...props }: SlotProps & { name: SlotName }) {
  const { registry } = useKeel()
  const components = registry.slotComponents(name, props.entity?.id)
  if (components.length === 0) return null
  return (
    <>
      {components.map((Component, index) => (
        <Component key={index} {...props} />
      ))}
    </>
  )
}
