// The iframe tells its parent (and Playwright) when the demo view has rendered: body[data-demo-ready="1"], plus
// body[data-demo-problem="1"] when a problem alert is shown (informational alerts carry data-demo-info; the zone hint is informational too). Polling keeps it independent of keel-react internals.
const isVisible = (el: Element) => (el as HTMLElement).offsetParent !== null || (el as HTMLElement).getClientRects().length > 0

export const viewRendered = (doc: Document): boolean => {
  if ([...doc.querySelectorAll('.mantine-Loader-root')].some(isVisible)) return false
  const grid = doc.querySelector('[data-testid="keel-grid"], [data-testid="keel-tree"], [data-testid="keel-trend"], [data-testid="keel-kanban"]')
  const form = doc.querySelector('form input, form textarea, form button[type="submit"]')
  const alert = doc.querySelector('[role="alert"]')
  return !!grid || !!form || !!alert || !!doc.querySelector('[data-demo-page], [data-testid="keel-security-matrix"], [data-testid="keel-settings-page"], [data-testid="keel-branding-page"], [data-testid="keel-users-page"], [data-testid="keel-user-detail"], [data-testid="keel-account-page"], [data-testid="keel-tenants-page"], [data-testid="keel-dashboard"], [data-testid="keel-attachments"], [data-testid="keel-alarm-console"], [data-testid="keel-graph"], [data-testid="keel-series-panel"], [data-testid="keel-object-sets"], [data-testid="keel-calendars"], [data-testid="keel-dash-page"], [data-testid="keel-dashbuild-list"], [data-testid="keel-dashbuild"], [data-testid="keel-dashbuild-cannot-create"]')
}

export const startReadySignal = (doc: Document = document): (() => void) => {
  const timer = setInterval(() => {
    const body = doc.body
    const ready = viewRendered(doc)
    const problem = !!doc.querySelector('.mantine-Alert-root[role="alert"]:not([data-testid="keel-object-errors"]):not([data-testid="keel-zone-hint"]):not([data-demo-info])')
    if (ready && body.dataset.demoReady !== '1') {
      body.dataset.demoReady = '1'
      window.parent?.postMessage({ type: 'keel-demo-ready', problem }, window.location.origin)
    }
    if (problem) body.dataset.demoProblem = '1'
    else delete body.dataset.demoProblem
  }, 250)
  return () => clearInterval(timer)
}
