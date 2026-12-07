import { createDefaultRegistry, enumBadgeCell, registerViewOverrides, type OverrideModules } from '@keel/react'
import { RatingCell } from './cells/RatingCell'
import { RatingEditor } from './editors/RatingEditor'
import { copyLinkController } from './controllers/CopyLinkController'
import { ticketCloseController, ticketEstimateController, ticketPriorityController } from './controllers/ticketControllers'
import './controllers/messages'
import { EntityIds } from './generated/keel.g'

/**
 * The demo app's registry: framework defaults + custom editors and list cells + view overrides. Overrides are collected at build time:
 * "overrides/<ViewId>.tsx" replaces the view with that id (e.g. Demo.Book.DetailView).
 */
export const createAppRegistry = () => {
  // #region demo:editor
  const registry = createDefaultRegistry().registerEditor({ alias: 'rating' }, RatingEditor)
  // #endregion
  // #region demo:cells
  // List cells by alias: stars for Book.Rating, colored badges for Order.Status ([Member(EditorAlias = "orderStatus")]).
  registry
    .registerCell({ alias: 'rating' }, RatingCell)
    .registerCell({ alias: 'orderStatus' }, enumBadgeCell({ New: 'blue', Paid: 'teal', Shipped: 'green', Cancelled: 'red' }))
  // #endregion
  // #region demo:controllers
  // View controllers: a global one (every view), entity + view-kind targets; they run in registration order (or target.order).
  registry
    .registerController({ view: 'detail' }, copyLinkController)
    .registerController({ entity: EntityIds.Ticket, view: 'detail' }, ticketPriorityController)
    .registerController({ entity: EntityIds.Ticket, view: 'list' }, ticketCloseController)
    .registerController({ entity: EntityIds.Ticket, view: 'detail' }, ticketEstimateController)
  // #endregion
  // #region demo:overrides
  const overrides = import.meta.glob('./overrides/**/*.tsx', { eager: true }) as OverrideModules
  registerViewOverrides(registry, overrides)
  // #endregion
  return registry
}
