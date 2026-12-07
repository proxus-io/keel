import { describe, expect, it } from 'vitest'
import { compareCodePoints, foldContains, foldEndsWith, foldStartsWith, foldText } from '../src/api/keelText'
import { evaluate } from '../src/api/evaluate'
import type { EntityMeta } from '../src/api/types'
import vectors from './fixtures/fold-vectors.json'

const ops = { contains: foldContains, startsWith: foldStartsWith, endsWith: foldEndsWith } as const

describe('foldText (KeelText.Fold port)', () => {
  it.each(vectors.fold as [string, string][])('folds %s', (input, expected) => {
    expect(foldText(input)).toBe(expected)
  })

  it.each(vectors.match as [string, string, keyof typeof ops, boolean][])('%s %s %s → %s', (value, pattern, op, expected) => {
    expect(ops[op](value, pattern)).toBe(expected)
  })

  it('differs from toLowerCase on İ and final sigma', () => {
    expect('İ'.toLowerCase()).toBe('i̇')
    expect(foldText('İ')).toBe('i')
    expect(foldText('ΟΣ')).toBe('οσ')
  })

  it('keeps lone surrogates and compares in code point order', () => {
    expect(foldText('A\ud800B')).toBe('a\ud800b')
    expect(compareCodePoints('￿', '😀')).toBeLessThan(0) // UTF-16 '<' says the opposite
    expect(compareCodePoints('B', 'a')).toBeLessThan(0)
    expect(compareCodePoints('a', 'a')).toBe(0)
  })

  it('drives conditional appearance like the server', () => {
    const entity = { members: [{ name: 'City', dataType: 'string', nullable: false }] } as unknown as EntityMeta
    expect(evaluate(entity, { field: 'City', op: 'startsWith', value: 'ist' }, { City: 'İstanbul' })).toBe(true)
    expect(evaluate(entity, { field: 'City', op: 'contains', value: 'ss' }, { City: 'Straße' })).toBe(false)
  })
})
