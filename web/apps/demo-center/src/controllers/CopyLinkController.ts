import type { ViewController } from '@keel/react'

// #region demo:copy-link
/**
 * A global controller (no target entity): every detail view of a saved object gets a "Copy link" client action. Client actions
 * live only while the controller is active; the framework removes them when the view closes.
 */
export const copyLinkController: ViewController = {
  name: 'CopyLink',
  activated: (ctx) => {
    if (ctx.view.mode !== 'edit') return
    return ctx.addAction({
      id: 'demo.copyLink',
      caption: ctx.t('demo.copyLink'),
      icon: 'link',
      target: 'actionBar',
      selection: 'single',
      run: async () => {
        const url = window.location.href
        try {
          await navigator.clipboard.writeText(url)
          ctx.notify({ message: ctx.t('demo.linkCopied'), color: 'green' })
        } catch {
          // Clipboard access can be refused (e.g. inside an iframe): show the link instead.
          ctx.notify({ message: ctx.t('demo.linkCopyFailed', { url }), color: 'yellow' })
        }
      },
    })
  },
}
// #endregion
