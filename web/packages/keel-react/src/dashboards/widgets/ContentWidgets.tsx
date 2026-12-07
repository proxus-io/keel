// Content widgets: Markdown (safe subset, ${var} interpolation), image (https / app-relative URL, fit) and dashboard links.

import { Button, Group, Stack, UnstyledButton } from '@mantine/core'
import { IconArrowRight, IconExternalLink, IconPhotoOff } from '@tabler/icons-react'
import { t } from '../../i18n/i18n'
import { SafeMarkdown } from '../../views/dashboard/SafeMarkdown'
import { useDashboardRuntime } from '../data/runtime'
import { localText } from '../format/fieldConfig'
import type { WidgetRenderProps } from '../registry'
import { interpolate, linkSearch, linkTarget, useDashNavigate } from './links'
import { optionsOf } from './widgetOptions'
import { WidgetEmpty } from './WidgetState'

export function MarkdownWidgetView({ widget }: WidgetRenderProps) {
  const o = optionsOf('markdown', widget)
  const runtime = useDashboardRuntime()
  const source = interpolate(o.content, runtime.variables)
  if (!source.trim()) return <WidgetEmpty text={t('dashview.markdown.empty')} />
  return <div className="keel-dash-markdown" data-testid="keel-dash-markdown"><SafeMarkdown source={source} /></div>
}

/** Image URLs allowed: https and app-relative paths (no data:, javascript:, http:). */
export const safeImageUrl = (url: string): string | null => {
  const u = url.trim()
  if (/^https:\/\//i.test(u)) return u
  if (u.startsWith('/') && !u.startsWith('//')) return u
  return null
}

export function ImageWidgetView({ widget }: WidgetRenderProps) {
  const o = optionsOf('image', widget)
  const src = safeImageUrl(o.url)
  if (!src) return <WidgetEmpty text={t('dashview.image.none')} />
  return (
    <div className="keel-dash-image" data-testid="keel-dash-image">
      <img src={src} alt={o.alt || localText(widget.title)} loading="lazy" referrerPolicy="no-referrer" style={{ objectFit: o.fit }}
        onError={(e) => {
          e.currentTarget.style.display = 'none'
          e.currentTarget.nextElementSibling?.removeAttribute('hidden')
        }} />
      <div hidden className="keel-dash-state"><IconPhotoOff size={28} aria-label={t('dashview.image.failed')} /></div>
    </div>
  )
}

export function LinksWidgetView({ widget, editing }: WidgetRenderProps) {
  const o = optionsOf('links', widget)
  const runtime = useDashboardRuntime()
  const navigate = useDashNavigate()
  const links = (widget.links ?? []).flatMap((l) => {
    const target = linkTarget(interpolate(l.target, runtime.variables, true), linkSearch(l, runtime.time, runtime.variables))
    return target ? [{ title: localText(l.title), target }] : []
  })
  if (links.length === 0) return <WidgetEmpty text={t('dashview.links.none')} />
  const go = (target: (typeof links)[number]['target']) => (editing ? undefined : navigate(target))
  if (o.variant === 'list') {
    return (
      <Stack gap={2} className="keel-dash-links" data-testid="keel-dash-links">
        {links.map((l, i) => (
          <UnstyledButton key={i} className="keel-dash-link-row" onClick={() => go(l.target)}>
            <span>{l.title}</span>
            {l.target.kind === 'external' ? <IconExternalLink size={14} aria-label={t('dashview.links.external')} /> : <IconArrowRight size={14} aria-hidden />}
          </UnstyledButton>
        ))}
      </Stack>
    )
  }
  return (
    <Group gap="xs" className="keel-dash-links" data-testid="keel-dash-links" p={4}>
      {links.map((l, i) => (
        <Button key={i} variant="light" size="sm" onClick={() => go(l.target)}
          rightSection={l.target.kind === 'external' ? <IconExternalLink size={14} aria-label={t('dashview.links.external')} /> : <IconArrowRight size={14} aria-hidden />}>
          {l.title}
        </Button>
      ))}
    </Group>
  )
}
