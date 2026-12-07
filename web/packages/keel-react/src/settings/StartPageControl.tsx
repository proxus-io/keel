// The `ui.startPage` picker: the app's home, the code dashboards the server offers as choices, and the runtime dashboards the caller can
// see (`dash-{uuid}`; the server accepts any runtime dashboard id and checks visibility when the start page opens).

import { Select } from '@mantine/core'
import { useEffect } from 'react'
import { useDashboards } from '../dashboards/api/hooks'
import { t } from '../i18n/i18n'
import { rememberStartPageCaption, startPageCaption } from '../views/dashboard/dashboardModel'
import { runtimeStartPage, type SettingEntry, type SettingValue } from './settings'

const choiceText = (value: string): string => {
  if (value === 'home') {
    const key = 'settings.choice.ui.startPage.home'
    const text = t(key)
    return text === key ? value : text
  }
  return startPageCaption(value) ?? value
}

export function StartPageControl({ entry, label, value, onChange, disabled, clearable, testId }: {
  entry: SettingEntry
  label: string
  value: string | null
  onChange: (value: SettingValue) => void
  disabled?: boolean
  clearable?: boolean
  testId: string
}) {
  const list = useDashboards()
  const runtime = (list.data?.items ?? []).filter((d) => d.kind === 'runtime').map((d) => ({ value: runtimeStartPage(d.id), label: d.title }))
  useEffect(() => {
    for (const d of list.data?.items ?? []) if (d.kind === 'runtime') rememberStartPageCaption(runtimeStartPage(d.id), d.title)
  }, [list.data])
  const code = (entry.choices ?? []).map((c) => ({ value: c, label: choiceText(c) }))
  const data = [
    ...code,
    ...(runtime.length > 0 ? [{ group: t('settings.startPage.runtime'), items: runtime.filter((r) => !code.some((c) => c.value === r.value)) }] : []),
  ]
  // A runtime dashboard that is no longer listed (deleted, unshared) stays selectable by its id until changed.
  if (value && !code.some((c) => c.value === value) && !runtime.some((r) => r.value === value)) data.push({ value, label: choiceText(value) })
  return (
    <Select aria-label={label} size="xs" w={260} value={value} onChange={(v) => onChange(v)} clearable={clearable} placeholder={t('settings.notSet')}
      disabled={disabled} allowDeselect={false} searchable={code.length + runtime.length > 8} data={data} data-testid={testId} />
  )
}
