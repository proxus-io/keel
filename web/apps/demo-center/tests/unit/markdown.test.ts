import { describe, expect, it } from 'vitest'
import { isSafeHref, renderMarkdown } from '../../src/center/safeMarkdown'

// Security review http-6: catalog Markdown must never render script-capable links (marked passes javascript: through).
describe('renderMarkdown links', () => {
  it.each([
    '[a](javascript:alert(1))',
    '[a](JavaScript:alert(1))',
    '[a](<javascript:alert(1)>)',
    '<javascript:alert(1)>',
    '[a](&#106;avascript:alert(1))',
    '[a](javascript&#58;alert(1))',
    '[a](data:text/html,<script>alert(1)</script>)',
    '[a](vbscript:msgbox)',
  ])('drops the link of %s', (md) => {
    const html = renderMarkdown(md)
    expect(html).not.toMatch(/<a\s/i)
    expect(html).not.toMatch(/href=/i)
  })

  it('drops script-capable image sources', () => {
    expect(renderMarkdown('![x](javascript:alert(1))')).not.toMatch(/<img/i)
  })

  it.each([
    ['[as viewer](?as=viewer)', '?as=viewer'],
    ['[top](#top)', '#top'],
    ['[docs](/docs/security)', '/docs/security'],
    ['[site](https://keel.dev/a?b=1&c=2)', 'https://keel.dev/a?b=1&amp;c=2'],
    ['[plain](http://example.com)', 'http://example.com'],
    ['[page](guide/page.md)', 'guide/page.md'],
  ])('keeps the safe link %s', (md, href) => {
    expect(renderMarkdown(md)).toContain(`href="${href}"`)
  })

  it('classifies hrefs', () => {
    expect(isSafeHref('?as=viewer&lang=tr')).toBe(true)
    expect(isSafeHref('mailto:a@b.c')).toBe(false)
    expect(isSafeHref(' javascript:alert(1)')).toBe(false)
  })
})
