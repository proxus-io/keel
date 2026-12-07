import { ActionIcon, Menu, Text, Tooltip } from '@mantine/core'
import { IconLanguage } from '@tabler/icons-react'
import { useMeta } from '../api/hooks'
import { localeName, matchUiLocale, t } from '../i18n/i18n'
import { useI18n } from '../i18n/I18nContext'

/**
 * Language switcher: the locales the server has texts for (meta.locales) that the UI can show, else the UI catalogs.
 * Hidden when there is only one, or when the organization locked the language (setting `ui.locale`).
 */
export function LocaleMenu() {
  const { locale, locales, setLocale, localeLocked } = useI18n()
  const meta = useMeta()
  const server = meta.data?.locales
  const offered = server ? [...new Set(server.map((l) => matchUiLocale(l)))].filter((l) => locales.includes(l)) : locales
  if (offered.length < 2 || localeLocked) return null
  return (
    <Menu position="bottom-end" shadow="md">
      <Menu.Target>
        <Tooltip label={t('shell.language')}>
          <ActionIcon variant="default" size="md" aria-label={`${t('shell.language')}: ${localeName(locale)}`} data-testid="keel-locale-menu">
            <IconLanguage size={16} />
          </ActionIcon>
        </Tooltip>
      </Menu.Target>
      <Menu.Dropdown>
        <Menu.Label>{t('shell.language')}</Menu.Label>
        {offered.map((l) => (
          <Menu.Item
            key={l}
            lang={l}
            onClick={() => setLocale(l)}
            data-testid={`keel-locale-${l}`}
            rightSection={l === locale ? <Text fz="xs">✓</Text> : null}
            fw={l === locale ? 650 : undefined}
          >
            {localeName(l)}
          </Menu.Item>
        ))}
      </Menu.Dropdown>
    </Menu>
  )
}
