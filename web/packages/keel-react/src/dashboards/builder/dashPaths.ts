// Routes of runtime dashboards: the list page, the viewer, the builder (edit / new, optionally from a starter template).

const seg = (value: string) => encodeURIComponent(value)

export const dashPaths = {
  list: () => '/_keel/dashboards',
  view: (id: string) => `/_keel/d/${seg(id)}`,
  edit: (id: string) => `/_keel/d/${seg(id)}/edit`,
  create: (template?: string) => '/_keel/d/new' + (template ? `?template=${seg(template)}` : ''),
} as const
