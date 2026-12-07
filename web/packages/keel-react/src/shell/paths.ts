// URL scheme of the model-driven shell: /<entityId> (ListView), /<entityId>/new, /<entityId>/<id> (DetailView), /_keel/security, /_keel/branding, /_keel/settings, /_keel/alarms.
const seg = (value: string) => encodeURIComponent(value)

export const paths = {
  list: (entityId: string) => `/${seg(entityId)}`,
  create: (entityId: string) => `/${seg(entityId)}/new`,
  detail: (entityId: string, id: string) => `/${seg(entityId)}/${seg(id)}`,
  /** The permission debugger (administrators); `entity` / `object` prefill Explain ("Why?"). */
  security: (target?: { entity: string; object?: string }) =>
    '/_keel/security' + (target ? `?entity=${seg(target.entity)}${target.object ? `&object=${seg(target.object)}` : ''}` : ''),
  /** Tenant branding (editors; read-only for everyone else). */
  branding: () => '/_keel/branding',
  /** The settings page (`tab=org`: the organization defaults, for administrators). */
  settings: (tab?: 'org') => '/_keel/settings' + (tab ? `?tab=${tab}` : ''),
  /** User administration (`Keel.$users`) and one user. */
  users: () => '/_keel/users',
  user: (id: string) => `/_keel/users/${seg(id)}`,
  /** The signed-in user's account (`/api/me`). */
  account: () => '/_keel/account',
  /** A dashboard (`Module.Name`). */
  dashboard: (id: string) => `/_keel/dashboards/${seg(id)}`,
  /** Operators: every tenant. */
  tenants: () => '/_keel/tenants',
  /** Object sets: list, counts, edit and delete (`/api/object-sets`). */
  objectSets: () => '/_keel/object-sets',
  /** Work calendars of the tenant (shifts, production days, holidays). */
  calendars: () => '/_keel/calendars',
  /** The graph explorer around one object. */
  graph: (entityId: string, id: string) => `/_keel/graph/${seg(entityId)}/${seg(id)}`,
  /** Scheduled reports and subscriptions (mine; administrators also the organization's). */
  schedules: () => '/_keel/schedules',
  /** The alarm console; `alarm` opens one alarm, `severity` / `state` preset the filters. */
  alarms: (options?: { alarm?: string; severity?: string; state?: string }) => {
    const params = new URLSearchParams()
    if (options?.alarm) params.set('alarm', options.alarm)
    if (options?.severity) params.set('severity', options.severity)
    if (options?.state) params.set('state', options.state)
    return '/_keel/alarms' + (params.size ? `?${params}` : '')
  },
} as const
