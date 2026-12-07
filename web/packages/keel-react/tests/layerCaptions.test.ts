import { describe, expect, it } from 'vitest'
import { resolveLayerCaption, withLayerCaption } from '../src/api/layerCaptions'

describe('layer captions', () => {
  const caption = { tr: 'Fiyatlar', en: 'Prices', 'de-CH': 'Preise (CH)' }

  it('resolves exact tag, language, en, then first entry', () => {
    expect(resolveLayerCaption(caption, 'tr')).toBe('Fiyatlar')
    expect(resolveLayerCaption(caption, 'tr-TR')).toBe('Fiyatlar')
    expect(resolveLayerCaption(caption, 'de-ch')).toBe('Preise (CH)')
    expect(resolveLayerCaption(caption, 'fr')).toBe('Prices')
    expect(resolveLayerCaption({ tr: 'Ürün' }, 'de')).toBe('Ürün')
    expect(resolveLayerCaption('Plain', 'tr')).toBe('Plain')
    expect(resolveLayerCaption(null, 'tr')).toBeUndefined()
  })

  it('adds, replaces and removes languages', () => {
    expect(withLayerCaption('Prices', 'tr', 'Fiyatlar')).toEqual({ en: 'Prices', tr: 'Fiyatlar' })
    expect(withLayerCaption({ en: 'Prices', TR: 'x' }, 'tr', 'Fiyatlar')).toEqual({ en: 'Prices', TR: 'Fiyatlar' })
    expect(withLayerCaption({ en: 'Prices', tr: 'Fiyatlar' }, 'en', '')).toEqual({ tr: 'Fiyatlar' })
    expect(withLayerCaption({ tr: 'Fiyatlar' }, 'tr', '')).toBeNull()
    const many = Object.fromEntries(Array.from({ length: 16 }, (_, i) => [`l${String.fromCharCode(97 + i)}`, 'x']))
    expect(() => withLayerCaption(many, 'zz', 'y')).toThrow()
  })
})
