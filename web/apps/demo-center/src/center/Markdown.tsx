import { useNavigate } from '@tanstack/react-router'
import type { MouseEvent } from 'react'
import { renderMarkdown } from './safeMarkdown'

// Links starting with "?" (e.g. [as viewer](?as=viewer)) change the feature page's search params instead of leaving the page.
// Rendering (no raw HTML, safe hrefs only) lives in safeMarkdown.ts.

export function Markdown({ text, inline = true }: { text: string; inline?: boolean }) {
  const navigate = useNavigate()
  const onClick = (e: MouseEvent<HTMLElement>) => {
    const anchor = (e.target as HTMLElement).closest('a')
    const href = anchor?.getAttribute('href')
    if (!href?.startsWith('?')) return
    e.preventDefault()
    const params = Object.fromEntries(new URLSearchParams(href.slice(1)))
    void navigate({ to: '.', search: (prev: Record<string, unknown>) => ({ ...prev, ...params }) })
  }
  return <span className="demo-markdown" onClick={onClick} dangerouslySetInnerHTML={{ __html: renderMarkdown(text, inline) }} />
}
