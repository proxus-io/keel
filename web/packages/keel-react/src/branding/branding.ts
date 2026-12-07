import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ifMatch, rawBody, type KeelClient } from '../api/client'
import { useKeel } from '../context'
import type { MessageKey } from '../i18n/messages.en'
import { HEX_COLOR } from '../theme/color'
import { isPresetId } from '../theme/presets'
import { KEEL_FONT_IDS, KEEL_RADII, type KeelFontId, type KeelRadius } from '../theme/spec'

export type BrandingImageSlot = 'logoLight' | 'logoDark' | 'favicon'
export const BRANDING_IMAGE_SLOTS: readonly BrandingImageSlot[] = ['logoLight', 'logoDark', 'favicon']
/** Raster types the server accepts for branding images (sniffed from the bytes; never SVG). */
export const BRANDING_IMAGE_TYPES = ['image/png', 'image/jpeg', 'image/webp'] as const
export const MAX_APP_NAME_LENGTH = 60

/** The tokens a tenant administrator edits (null = application default). */
export interface BrandingTokens {
  appName: string | null
  primaryColor: string | null
  radius: KeelRadius | null
  font: KeelFontId | null
  theme: string | null
}

export interface BrandingImage {
  contentType: string
  sha256: string
  size: number
}

/** `GET /api/branding`: the caller's tenant branding (`version` 0 = nothing stored) and whether the caller may change it. */
export interface Branding extends BrandingTokens {
  logoLight: BrandingImage | null
  logoDark: BrandingImage | null
  favicon: BrandingImage | null
  version: number
  canEdit: boolean
}

export const emptyBrandingTokens: BrandingTokens = { appName: null, primaryColor: null, radius: null, font: null, theme: null }

/**
 * Client-side check of the tokens (the server validates again and is authoritative): field → i18n message key. Mirrors the server rules
 * so the form can show errors before saving.
 */
export const validateBrandingTokens = (tokens: BrandingTokens): Partial<Record<keyof BrandingTokens, MessageKey>> => {
  const errors: Partial<Record<keyof BrandingTokens, MessageKey>> = {}
  const name = tokens.appName?.trim() ?? ''
  if (name.length > MAX_APP_NAME_LENGTH || /\p{Cc}/u.test(name)) errors.appName = 'branding.error.appName'
  if (tokens.primaryColor && !HEX_COLOR.test(tokens.primaryColor.trim())) errors.primaryColor = 'branding.error.color'
  if (tokens.radius && !KEEL_RADII.includes(tokens.radius)) errors.radius = 'branding.error.choice'
  if (tokens.font && !KEEL_FONT_IDS.includes(tokens.font)) errors.font = 'branding.error.choice'
  if (tokens.theme && !isPresetId(tokens.theme)) errors.theme = 'branding.error.choice'
  return errors
}

/** The tokens of a branding document (for forms and the theme). */
export const brandingTokens = (b: Branding | null | undefined): BrandingTokens =>
  b ? { appName: b.appName, primaryColor: b.primaryColor, radius: b.radius, font: b.font, theme: b.theme } : emptyBrandingTokens

/** Branding requests of a {@link KeelClient}. */
export const brandingApi = (client: KeelClient) => ({
  get: async (signal?: AbortSignal): Promise<Branding> => (await client.send('GET', '/branding', undefined, signal)).json() as Promise<Branding>,
  save: async (tokens: BrandingTokens, version?: number | null): Promise<Branding> =>
    (await client.send('PUT', '/branding', tokens, undefined, version == null ? undefined : ifMatch(String(version)))).json() as Promise<Branding>,
  reset: async (): Promise<Branding> => (await client.send('DELETE', '/branding')).json() as Promise<Branding>,
  saveImage: async (slot: BrandingImageSlot, file: Blob): Promise<Branding> =>
    (await client.send('PUT', `/branding/assets/${slot}`, rawBody(file), undefined, { 'Content-Type': file.type || 'application/octet-stream' })).json() as Promise<Branding>,
  deleteImage: async (slot: BrandingImageSlot): Promise<Branding> => (await client.send('DELETE', `/branding/assets/${slot}`)).json() as Promise<Branding>,
  /** The image bytes; `sha256` makes the URL content-addressed (cacheable, never stale). */
  image: async (slot: BrandingImageSlot, sha256: string, signal?: AbortSignal): Promise<Blob> =>
    (await client.send('GET', `/branding/assets/${slot}?v=${encodeURIComponent(sha256)}`, undefined, signal, { Accept: 'image/*' })).blob(),
})

export const brandingKey = ['keel', 'branding'] as const
/** Query key of the signed-in user's branding: per user, so a cached document never outlives a sign-in as someone of another tenant. */
const brandingQueryKey = (userId: string | undefined) => [...brandingKey, userId ?? 'anonymous'] as const

/** The tenant's branding (React Query; replaced by every change made through {@link useBrandingMutations}). Errors leave the defaults. */
export function useBranding(enabled = true) {
  const { client, user } = useKeel()
  return useQuery({
    queryKey: brandingQueryKey(user?.id),
    queryFn: ({ signal }) => brandingApi(client).get(signal),
    staleTime: 5 * 60_000,
    retry: false,
    enabled,
  })
}

/** Mutations of the branding admin page; each result replaces the cached document, so the whole app re-themes at once. */
export function useBrandingMutations() {
  const { client, user } = useKeel()
  const queryClient = useQueryClient()
  const api = brandingApi(client)
  const onSuccess = (b: Branding) => queryClient.setQueryData(brandingQueryKey(user?.id), b)
  return {
    save: useMutation({ mutationFn: (v: { tokens: BrandingTokens; version: number }) => api.save(v.tokens, v.version), onSuccess }),
    reset: useMutation({ mutationFn: () => api.reset(), onSuccess }),
    saveImage: useMutation({ mutationFn: (v: { slot: BrandingImageSlot; file: Blob }) => api.saveImage(v.slot, v.file), onSuccess }),
    deleteImage: useMutation({ mutationFn: (slot: BrandingImageSlot) => api.deleteImage(slot), onSuccess }),
  }
}
