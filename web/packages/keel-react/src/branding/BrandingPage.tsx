import { Alert, Button, ColorInput, Grid, Group, Loader, Modal, Select, Stack, Text, TextInput, Title } from '@mantine/core'
import { notifications } from '@mantine/notifications'
import { IconBrush, IconRestore } from '@tabler/icons-react'
import { useState } from 'react'
import { KeelApiError } from '../api/client'
import { t } from '../i18n/i18n'
import { generatePalette } from '../theme/color'
import { useKeelTheme } from '../theme/KeelThemeProvider'
import { themePresets } from '../theme/presets'
import { KEEL_FONT_IDS, KEEL_FONTS, KEEL_RADII, type KeelFontId, type KeelRadius } from '../theme/spec'
import { ThemePreview } from '../theme/ThemePreview'
import { presetLabel } from '../theme/ThemeMenu'
import { ProblemAlert, ViewProblem } from '../views/common/ProblemAlert'
import { brandingTokens, MAX_APP_NAME_LENGTH, useBranding, useBrandingMutations, validateBrandingTokens, type Branding, type BrandingImageSlot, type BrandingTokens } from './branding'
import { BrandingImages, isBrandingImageFile } from './BrandingImages'
import { KeelBrand } from './BrandingSync'

const SWATCHES = ['#3b5bdb', '#1a56db', '#0b7285', '#2b8a3e', '#c92a2a', '#5f3dc4', '#e8590c', '#343a40']
const orNull = (value: string | null | undefined): string | null => (value && value.trim().length > 0 ? value.trim() : null)

/**
 * Tenant branding (route `/_keel/branding`): users who may change it (administrators, `AllowBranding`) get a form with a live preview,
 * image uploads and a reset; everyone else sees the tenant's current branding read-only. The server validates every value again.
 */
export function BrandingPage() {
  const branding = useBranding()
  if (branding.isLoading) return <Loader size="sm" m="xl" aria-label={t('common.loading')} />
  if (branding.error || !branding.data) return <ViewProblem error={branding.error ?? new KeelApiError(404, undefined, 'Not found')} />
  // Remount the form when the stored version changes, so it starts from what is saved.
  return <BrandingEditor key={branding.data.version} branding={branding.data} />
}

function BrandingEditor({ branding }: { branding: Branding }) {
  const controller = useKeelTheme()
  const mutations = useBrandingMutations()
  const [draft, setDraft] = useState<BrandingTokens>(() => brandingTokens(branding))
  const [confirmReset, setConfirmReset] = useState(false)
  const editable = branding.canEdit
  const errors = validateBrandingTokens(draft)
  const set = <K extends keyof BrandingTokens>(key: K, value: BrandingTokens[K]) => setDraft((d) => ({ ...d, [key]: value }))
  const saved = brandingTokens(branding)
  const dirty = (Object.keys(saved) as (keyof BrandingTokens)[]).some((k) => (saved[k] ?? null) !== (orNull(draft[k]) ?? null))
  const failure = mutations.save.error ?? mutations.reset.error ?? mutations.saveImage.error ?? mutations.deleteImage.error
  const serverErrors = mutations.save.error instanceof KeelApiError ? mutations.save.error.fieldErrors : {}
  const fieldError = (key: keyof BrandingTokens) => (errors[key] ? t(errors[key]!) : serverErrors[key]?.[0])
  const presets = controller?.presets ?? themePresets()
  const busy = mutations.saveImage.isPending || mutations.deleteImage.isPending

  const save = () => {
    const tokens: BrandingTokens = {
      appName: orNull(draft.appName),
      primaryColor: orNull(draft.primaryColor)?.toLowerCase() ?? null,
      radius: draft.radius,
      font: draft.font,
      theme: draft.theme,
    }
    mutations.save.mutate(
      { tokens, version: branding.version },
      { onSuccess: () => notifications.show({ color: 'green', message: t('branding.saved') }) },
    )
  }
  const upload = (slot: BrandingImageSlot, file: File) => {
    if (!isBrandingImageFile(file)) {
      notifications.show({ color: 'red', message: t('branding.imageHint') })
      return
    }
    mutations.saveImage.mutate({ slot, file })
  }
  let swatch: string | null = null
  try {
    swatch = draft.primaryColor && !errors.primaryColor ? generatePalette(draft.primaryColor)[6] : null
  } catch {
    swatch = null
  }

  return (
    <Stack gap="md" data-testid="keel-branding-page" maw={1100}>
      <Group gap="xs">
        <IconBrush size={22} aria-hidden />
        <Title order={3}>{t('branding.title')}</Title>
      </Group>
      <Text fz="sm">{t('branding.intro')}</Text>
      {!editable ? (
        <Alert color="gray" data-testid="keel-branding-readonly">
          {t('branding.readOnly')}
        </Alert>
      ) : null}
      {failure ? <ProblemAlert error={failure} /> : null}
      <Grid gap="lg">
        <Grid.Col span={{ base: 12, md: 6 }}>
          <Stack gap="sm" component="form" onSubmit={(e) => (e.preventDefault(), editable && dirty && Object.keys(errors).length === 0 && save())}>
            <TextInput
              label={t('branding.appName')}
              description={t('branding.appNameHint')}
              value={draft.appName ?? ''}
              onChange={(e) => set('appName', e.currentTarget.value)}
              maxLength={MAX_APP_NAME_LENGTH}
              readOnly={!editable}
              error={fieldError('appName')}
              data-testid="keel-branding-appName"
            />
            <ColorInput
              label={t('branding.primaryColor')}
              description={t('branding.primaryColorHint')}
              value={draft.primaryColor ?? ''}
              onChange={(v) => set('primaryColor', v)}
              format="hex"
              swatches={SWATCHES}
              placeholder={t('branding.useDefault')}
              readOnly={!editable}
              disallowInput={!editable}
              error={fieldError('primaryColor')}
              rightSection={swatch ? <span aria-hidden style={{ width: 14, height: 14, borderRadius: 3, background: swatch }} /> : undefined}
              data-testid="keel-branding-primaryColor"
            />
            <Select
              label={t('branding.radius')}
              data={KEEL_RADII.map((r) => ({ value: r, label: r.toUpperCase() }))}
              value={draft.radius}
              onChange={(v) => set('radius', (v as KeelRadius | null) ?? null)}
              placeholder={t('branding.useDefault')}
              clearable
              readOnly={!editable}
              error={fieldError('radius')}
              data-testid="keel-branding-radius"
            />
            <Select
              label={t('branding.font')}
              data={KEEL_FONT_IDS.map((f) => ({ value: f, label: t(`branding.font.${f}`) }))}
              value={draft.font}
              onChange={(v) => set('font', (v as KeelFontId | null) ?? null)}
              placeholder={t('branding.useDefault')}
              clearable
              readOnly={!editable}
              error={fieldError('font')}
              renderOption={({ option }) => <span style={{ fontFamily: KEEL_FONTS[option.value as KeelFontId] }}>{option.label}</span>}
              data-testid="keel-branding-font"
            />
            <Select
              label={t('branding.theme')}
              description={t('branding.themeHint')}
              data={presets.map((p) => ({ value: p.id, label: presetLabel(p) }))}
              value={draft.theme}
              onChange={(v) => set('theme', v ?? null)}
              placeholder={t('branding.useDefault')}
              clearable
              readOnly={!editable}
              error={fieldError('theme')}
              data-testid="keel-branding-theme"
            />
            {editable ? (
              <Group gap="xs" mt="xs">
                <Button type="submit" disabled={!dirty || Object.keys(errors).length > 0} loading={mutations.save.isPending} data-testid="keel-branding-save">
                  {t('branding.save')}
                </Button>
                <Button variant="default" disabled={!dirty} onClick={() => setDraft(saved)}>
                  {t('branding.discard')}
                </Button>
                <Button
                  variant="subtle"
                  color="red"
                  leftSection={<IconRestore size={14} />}
                  disabled={branding.version === 0}
                  onClick={() => setConfirmReset(true)}
                  data-testid="keel-branding-reset"
                >
                  {t('branding.reset')}
                </Button>
              </Group>
            ) : null}
          </Stack>
          <Title order={5} mt="lg" mb="xs">
            {t('branding.images')}
          </Title>
          <BrandingImages branding={branding} editable={editable} busy={busy} onUpload={upload} onRemove={(slot) => mutations.deleteImage.mutate(slot)} />
        </Grid.Col>
        <Grid.Col span={{ base: 12, md: 6 }}>
          <Title order={5} mb="xs">
            {t('branding.preview')}
          </Title>
          <ThemePreview
            presetId={orNull(draft.theme) ?? undefined}
            tokens={errors.primaryColor ? { ...draft, primaryColor: null } : draft}
            header={draft.appName ? <Text fw={700}>{draft.appName}</Text> : <KeelBrand />}
          />
        </Grid.Col>
      </Grid>
      <Modal opened={confirmReset} onClose={() => setConfirmReset(false)} title={t('branding.reset')} centered>
        <Stack gap="md">
          <Text fz="sm">{t('branding.resetConfirm')}</Text>
          <Group justify="flex-end" gap="xs">
            <Button variant="default" onClick={() => setConfirmReset(false)}>
              {t('common.cancel')}
            </Button>
            <Button
              color="red"
              loading={mutations.reset.isPending}
              onClick={() => mutations.reset.mutate(undefined, { onSettled: () => setConfirmReset(false) })}
              data-testid="keel-branding-reset-confirm"
            >
              {t('branding.reset')}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Stack>
  )
}
