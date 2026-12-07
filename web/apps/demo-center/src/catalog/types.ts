/** One feature.json (samples/DemoCenter.Module/Features/<Area>/<Feature>/feature.json); schema: catalog/feature.schema.json. */
export type FeatureStatus = 'ready' | 'preview' | 'planned'

export interface DemoSpec {
  label: string
  kind: 'list' | 'detail' | 'create' | 'page' | 'code'
  entity?: string
  id?: string
  view?: string
  page?: string
  height?: number
  live?: boolean
}

export interface CodeRef {
  path: string
  region?: string
  title?: string
}

export interface FeatureModel {
  entities?: string[]
  views?: string[]
  actions?: string[]
  collections?: string[]
  stateMachines?: string[]
  roles?: string[]
}

export interface Feature {
  id: string
  area: string
  title: string
  summary: string
  status: FeatureStatus
  priority: 'P1' | 'P2'
  order: number
  since: string
  updated?: string
  whatsNew?: string | null
  tags?: string[]
  covers?: string[]
  docs?: string[]
  personas: string[]
  compare?: string[]
  model?: FeatureModel
  demos: DemoSpec[]
  code: CodeRef[]
  tryThis: string[]
  tests?: string[]
  related?: string[]
  /** Repo-relative folder of the feature.json (computed). */
  folder: string
}

export interface Area {
  id: string
  title: string
  icon: string
  order: number
  summary: string
}
