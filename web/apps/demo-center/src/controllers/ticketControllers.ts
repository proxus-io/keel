import type { ControllerContext, ViewController } from '@keel/react'
import { TicketPriority, TicketStatus } from '../generated/keel.g'

const isoDate = (date: Date) =>
  `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, '0')}-${String(date.getDate()).padStart(2, '0')}`

// #region demo:priority
/**
 * Entity controller (Demo.Ticket detail views): the due date depends on the priority. Low hides it, High / Critical make it required
 * with its own caption and fill an empty one with a computed default (Critical: tomorrow, High: in 3 days). The rule runs when the
 * object is loaded and whenever the user changes the priority.
 */
export const ticketPriorityController = (): ViewController => {
  const apply = (ctx: ControllerContext, userChange: boolean) => {
    const priority = Number(ctx.getValue('Priority'))
    const urgent = priority >= TicketPriority.High
    const caption = ctx.view.entity.members.find((m) => m.name === 'Priority')?.enumValues?.find((v) => v.value === priority)?.caption ?? ''
    ctx.setMemberState('DueOn', null) // replaces this controller's earlier state of the member
    if (urgent) ctx.setMemberState('DueOn', { required: true, caption: ctx.t('demo.dueOnRequired', { priority: caption }) })
    else if (priority === TicketPriority.Low) ctx.setMemberState('DueOn', { hidden: true })
    if (urgent && userChange && !ctx.getValue('DueOn')) {
      const due = new Date()
      due.setDate(due.getDate() + (priority === TicketPriority.Critical ? 1 : 3))
      ctx.setValue('DueOn', isoDate(due)) // like a user edit: dirty, validated, saved with the form
      ctx.notify(ctx.t('demo.dueOnDefaulted', { date: isoDate(due), priority: caption }))
    }
  }
  return {
    name: 'TicketPriority',
    currentObjectChanged: (ctx) => apply(ctx, false),
    objectChanged: (ctx, change) => {
      if (change.member === 'Priority') apply(ctx, true)
    },
  }
}
// #endregion

// #region demo:close
/**
 * List controller (Demo.Ticket lists): "Close" is disabled with a reason while the selection mixes closed and open tickets. A UI
 * restriction only: the server still checks the action's TargetCriteria (Status != Closed) for every id.
 */
export const ticketCloseController: ViewController = {
  name: 'TicketClose',
  selectionChanged: (ctx, selection) => {
    const closed = selection.filter((row) => row.Status === TicketStatus.Closed).length
    const mixed = closed > 0 && closed < selection.length
    ctx.setActionState('Demo.Ticket.Close', mixed ? { disabled: true, reason: ctx.t('demo.closeMixed') } : null)
  },
}
// #endregion

// #region demo:estimate
const ESTIMATE_LIMIT = 40

/**
 * Saving controller (Demo.Ticket detail views): an estimate above 40 hours asks for confirmation; "Cancel" stops the save with a
 * message. The server's own rule (at most 80 hours) still applies after a confirmed save.
 */
export const ticketEstimateController: ViewController = {
  name: 'TicketEstimate',
  saving: async (ctx, e) => {
    const hours = Number(e.values.EstimateHours ?? 0)
    if (hours <= ESTIMATE_LIMIT) return
    const ok = await ctx.confirm({
      title: ctx.t('demo.estimateTitle'),
      message: ctx.t('demo.estimateConfirm', { hours, limit: ESTIMATE_LIMIT }),
      confirmLabel: ctx.t('demo.estimateKeep'),
    })
    if (!ok) e.cancel(ctx.t('demo.estimateCancelled'))
  },
}
// #endregion
