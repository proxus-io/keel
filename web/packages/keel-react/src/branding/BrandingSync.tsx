import { Group, Image, Text, useComputedColorScheme } from '@mantine/core'
import { useEffect, type ReactNode } from 'react'
import { useKeel } from '../context'
import { useObjectUrl } from '../editors/files'
import { t } from '../i18n/i18n'
import { useKeelTheme } from '../theme/KeelThemeProvider'
import { brandingApi, useBranding, type Branding, type BrandingImageSlot } from './branding'

/** An object URL of a branding image loaded with the bearer token (an `<img src>` cannot send it); null while loading or absent. */
export function useBrandingImage(branding: Branding | null | undefined, slot: BrandingImageSlot): string | null {
  const { client } = useKeel()
  // Read the hash eagerly: the React Compiler memoizes the loader on the values it reads, so `image!.sha256` inside the closure
  // would be dereferenced on every render even when there is no image.
  const sha256 = branding?.[slot]?.sha256 ?? null
  return useObjectUrl(sha256 ? `${slot}|${sha256}` : null, (signal) => brandingApi(client).image(slot, sha256 ?? '', signal)).url
}

/**
 * Applies the tenant's branding at runtime (rendered by KeelProvider): tokens and default preset go to {@link KeelThemeProvider} (when the
 * app uses it), the favicon and the app name to the document. Everything is restored when the branding is removed or the user signs
 * out. Branding needs the caller's tenant, so it applies after sign-in; the login screen shows the app's own theme.
 */
export function BrandingSync() {
  const branding = useBranding().data
  const controller = useKeelTheme()
  const setBranding = controller?.setBranding
  const key = branding ? `${branding.primaryColor}|${branding.radius}|${branding.font}|${branding.theme}` : ''
  useEffect(() => {
    if (!setBranding) return
    setBranding(branding ? { primaryColor: branding.primaryColor, radius: branding.radius, font: branding.font, theme: branding.theme } : null)
    // `key` summarizes the tokens; a refetch with equal tokens must not recompose the theme.
  }, [setBranding, key])
  useEffect(() => (setBranding ? () => setBranding(null) : undefined), [setBranding])
  const favicon = useBrandingImage(branding, 'favicon')
  useEffect(() => {
    if (!favicon || typeof document === 'undefined') return
    const existing = document.querySelector<HTMLLinkElement>('link[rel~="icon"]')
    const link = existing ?? Object.assign(document.createElement('link'), { rel: 'icon' })
    const previous = existing?.getAttribute('href') ?? null
    link.href = favicon
    if (!existing) document.head.appendChild(link)
    return () => {
      if (!existing) link.remove()
      else if (previous !== null) link.setAttribute('href', previous)
    }
  }, [favicon])
  const appName = branding?.appName ?? null
  useEffect(() => {
    if (!appName || typeof document === 'undefined') return
    const previous = document.title
    document.title = appName
    return () => {
      document.title = previous
    }
  }, [appName])
  return null
}

/**
 * The shell's brand: the tenant's logo (the dark-scheme logo in dark mode when there is one) and app name, else `fallback` (the app's
 * own brand). The logo's alt text is the app name, so a logo without visible name is still announced.
 */
export function KeelBrand({ fallback }: { fallback?: ReactNode }) {
  const branding = useBranding().data
  const scheme = useComputedColorScheme('light', { getInitialValueInEffect: true })
  const slot: BrandingImageSlot = scheme === 'dark' && branding?.logoDark ? 'logoDark' : 'logoLight'
  const logo = useBrandingImage(branding, slot)
  const name = branding?.appName ?? null
  if (!name && !branding?.[slot]) return <>{fallback ?? null}</>
  return (
    <Group gap={8} wrap="nowrap" data-testid="keel-brand">
      {logo ? <Image src={logo} alt={name ? '' : t('branding.logo')} h={28} w="auto" maw={160} fit="contain" data-testid="keel-brand-logo" /> : null}
      {name ? (
        <Text fw={700} fz="sm" truncate maw={220} data-testid="keel-brand-name">
          {name}
        </Text>
      ) : null}
    </Group>
  )
}
