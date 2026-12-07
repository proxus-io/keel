import { describe, expect, it } from 'vitest'
import { balanced, dedent, extract, regionNames } from '../../src/code/regions'

const cs = `using Keel;

#region demo:entity
public sealed partial class Book
{
    public Guid Id { get; set; }

    #region demo:rating
    [Member(EditorAlias = "rating")]
    public int Rating { get; set; }
    #endregion
}
#endregion
`

const ts = `import x from 'y'
export function f() {
  // #region demo:editor
  const a = 1
    const b = 2
  // #endregion
  return a
}
`

describe('regions', () => {
  it('lists region names in order', () => {
    expect(regionNames(cs)).toEqual(['entity', 'rating'])
    expect(regionNames(ts)).toEqual(['editor'])
  })

  it('extracts a nested region, dedented, without markers', () => {
    expect(extract(cs, 'rating')).toBe('[Member(EditorAlias = "rating")]\npublic int Rating { get; set; }')
  })

  it('extracts an outer region without the nested markers', () => {
    const body = extract(cs, 'entity')!
    expect(body.startsWith('public sealed partial class Book')).toBe(true)
    expect(body).toContain('public int Rating')
    expect(body).not.toContain('#region')
    expect(body).not.toContain('#endregion')
  })

  it('supports // markers (TS) and keeps relative indentation', () => {
    expect(extract(ts, 'editor')).toBe('const a = 1\n  const b = 2')
  })

  it('returns the whole file without markers when no region is given', () => {
    const whole = extract(cs)!
    expect(whole).toContain('using Keel;')
    expect(whole).not.toMatch(/#(end)?region/)
  })

  it('returns null for an unknown region', () => {
    expect(extract(cs, 'nope')).toBeNull()
  })

  it('checks balance', () => {
    expect(balanced(cs)).toBe(true)
    expect(balanced('#region demo:a\n')).toBe(false)
    expect(balanced('#endregion\n#region demo:a\n')).toBe(false)
  })

  it('dedents by the smallest indentation of non-empty lines', () => {
    expect(dedent(['    a', '', '      b'])).toEqual(['a', '', '  b'])
  })
})
