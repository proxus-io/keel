import { Group, NumberInput, SegmentedControl, Select, Stack, Switch, Text, TextInput } from '@mantine/core'
import { useState, type ReactNode } from 'react'
import { localeName, t } from '../i18n/i18n'
import { presetLabel } from '../theme/ThemeMenu'
import { useKeelTheme } from '../theme/KeelThemeProvider'
import { startPageCaption } from '../views/dashboard/dashboardModel'
import { StartPageControl } from './StartPageControl'
import { isValidSetting, SETTING_KEYS, type SettingEntry, type SettingValue } from './settings'
import { FormatLocaleControl, TimeZoneControl } from './RegionalControls'

/** The label of a setting: the UI catalog's `settings.key.{key}`, else the server's caption. */
export const settingLabel = (entry: SettingEntry): string => {
  const key = `settings.key.${entry.key}`
  const text = t(key)
  return text === key ? entry.caption : text
}

/** The label of a choice: `settings.choice.{key}.{value}`, locale names for `ui.locale`, else the value itself. */
export const choiceLabel = (entry: SettingEntry, value: string): string => {
  if (entry.key === SETTING_KEYS.locale) return localeName(value)
  if (entry.key === SETTING_KEYS.startPage && value !== 'home') return startPageCaption(value) ?? value
  const key = `settings.choice.${entry.key}.${value}`
  const text = t(key)
  return text === key ? value : text
}

export interface SettingControlProps {
  entry: SettingEntry
  value: SettingValue
  onChange: (value: SettingValue) => void
  disabled?: boolean
  /** Offer "not set" (the organization form: no value means the app default applies). */
  clearable?: boolean
  testId: string
}

/** The input of one setting by its type: segmented choices, a select (long lists, theme presets), a number, a switch or a token. */
export function SettingControl({ entry, value, onChange, disabled, clearable, testId }: SettingControlProps) {
  const theme = useKeelTheme()
  const label = settingLabel(entry)
  const [draft, setDraft] = useState<string | number>(typeof value === 'number' ? value : '')
  const [token, setToken] = useState(typeof value === 'string' ? value : '')
  if (entry.type === 'timeZone' || entry.key === SETTING_KEYS.timeZone) {
    return <TimeZoneControl label={label} value={typeof value === 'string' ? value : null} onChange={onChange} disabled={disabled} clearable={clearable} testId={testId} />
  }
  if (entry.type === 'locale' || entry.key === SETTING_KEYS.formatLocale) {
    return <FormatLocaleControl label={label} value={typeof value === 'string' ? value : null} onChange={onChange} disabled={disabled} clearable={clearable} testId={testId} />
  }
  if (entry.type === 'choice' && entry.key === SETTING_KEYS.startPage) {
    return <StartPageControl entry={entry} label={label} value={typeof value === 'string' ? value : null} onChange={onChange} disabled={disabled}
      clearable={clearable} testId={testId} />
  }
  if (entry.type === 'choice') {
    const choices = entry.choices ?? []
    if (choices.length <= 3 && !clearable) {
      return (
        <SegmentedControl
          aria-label={label}
          size="xs"
          value={typeof value === 'string' ? value : ''}
          onChange={onChange}
          disabled={disabled}
          data={choices.map((c) => ({ value: c, label: choiceLabel(entry, c) }))}
          data-testid={testId}
        />
      )
    }
    return (
      <Select
        aria-label={label}
        size="xs"
        w={220}
        value={typeof value === 'string' ? value : null}
        onChange={(v) => onChange(v)}
        clearable={clearable}
        placeholder={t('settings.notSet')}
        disabled={disabled}
        allowDeselect={false}
        data={choices.map((c) => ({ value: c, label: choiceLabel(entry, c) }))}
        data-testid={testId}
      />
    )
  }
  if (entry.type === 'token' && entry.key === SETTING_KEYS.theme && theme) {
    return (
      <Select
        aria-label={label}
        size="xs"
        w={220}
        value={typeof value === 'string' ? value : null}
        onChange={(v) => onChange(v)}
        clearable={clearable}
        placeholder={t('settings.notSet')}
        disabled={disabled}
        allowDeselect={false}
        data={theme.presets.map((p) => ({ value: p.id, label: presetLabel(p) }))}
        data-testid={testId}
      />
    )
  }
  if (entry.type === 'int') {
    const invalid = typeof draft === 'number' && !isValidSetting(entry, draft)
    const commit = () => {
      if (typeof draft === 'number' && isValidSetting(entry, draft) && draft !== value) onChange(draft)
      if (draft === '' && clearable && value !== null) onChange(null)
    }
    return (
      <NumberInput
        aria-label={label}
        size="xs"
        w={140}
        min={entry.min}
        max={entry.max}
        allowDecimal={false}
        value={draft}
        onChange={setDraft}
        onBlur={commit}
        onKeyDown={(e) => {
          if (e.key === 'Enter') commit()
        }}
        placeholder={clearable ? t('settings.notSet') : undefined}
        error={invalid ? t('settings.invalid', { min: entry.min ?? '', max: entry.max ?? '' }) : undefined}
        disabled={disabled}
        data-testid={testId}
      />
    )
  }
  if (entry.type === 'bool') {
    return <Switch aria-label={label} checked={value === true} onChange={(e) => onChange(e.currentTarget.checked)} disabled={disabled} data-testid={testId} />
  }
  const invalid = token !== '' && !isValidSetting(entry, token)
  return (
    <TextInput
      aria-label={label}
      size="xs"
      w={220}
      value={token}
      onChange={(e) => setToken(e.currentTarget.value)}
      onBlur={() => (token === '' ? clearable && onChange(null) : !invalid && token !== value && onChange(token))}
      placeholder={clearable ? t('settings.notSet') : undefined}
      error={invalid ? t('settings.invalidToken') : undefined}
      disabled={disabled}
      data-testid={testId}
    />
  )
}

const GROUPS = ['appearance', 'navigation', 'lists', 'language', 'regional'] as const

/** The settings in display order, grouped (known groups first, then any others). */
export const groupSettings = (entries: SettingEntry[]): [string, SettingEntry[]][] => {
  const groups = new Map<string, SettingEntry[]>()
  for (const g of GROUPS) groups.set(g, [])
  for (const e of entries) groups.set(e.group, [...(groups.get(e.group) ?? []), e])
  return [...groups].filter(([, list]) => list.length > 0)
}

export const groupLabel = (group: string): string => {
  const key = `settings.group.${group}`
  const text = t(key)
  return text === key ? group : text
}


/** One labeled setting row: label, source badge, lock state, control and actions. */
export function SettingRow({ entry, children, aside }: { entry: SettingEntry; children: ReactNode; aside?: ReactNode }) {
  return (
    <Group justify="space-between" wrap="wrap" gap="sm" py={6} data-testid={`keel-setting-${entry.key}`}>
      <Stack gap={2} style={{ minWidth: 200 }}>
        <Text fz="sm" fw={500}>
          {settingLabel(entry)}
        </Text>
        {aside}
      </Stack>
      <Group gap="xs" wrap="nowrap">
        {children}
      </Group>
    </Group>
  )
}
