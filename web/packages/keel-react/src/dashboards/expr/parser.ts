// Recursive-descent parser of dashboard expressions (grammar: index.ts) into ExprNode, with an LRU cache by source: expressions are
// re-parsed on every live tick otherwise.

import type { ExprInfo, ExprNode } from './index'
import { syntaxAt, tokenize, type RawError, type Token } from './lexer'

export const MAX_LENGTH = 1024
export const MAX_DEPTH = 64

type BinaryOp = Extract<ExprNode, { kind: 'binary' }>['op']
const CMP = new Set(['==', '!=', '<', '<=', '>', '>='])

class ParseFailure {
  constructor(readonly error: RawError) {}
}

const tokenError = (source: string, token: Token): RawError =>
  token.type === 'end' ? { code: 'syntax', at: source.length } : { ...syntaxAt(source, token.at), length: token.length, params: { token: source.slice(token.at, token.at + token.length) } }

const parseTokens = (source: string, tokens: Token[]): ExprNode => {
  let pos = 0
  let depth = 0
  const peek = (): Token => {
    const t = tokens[pos]!
    if (t.type === 'error') throw new ParseFailure(t.error)
    return t
  }
  const next = (): Token => {
    const t = peek()
    pos++
    return t
  }
  const isOp = (t: Token, ...ops: string[]): boolean => t.type === 'op' && ops.includes(t.value)
  const isWord = (t: Token, ...words: string[]): boolean => t.type === 'keyword' && words.includes(t.value)
  const fail = (t: Token): never => {
    throw new ParseFailure(tokenError(source, t))
  }
  const enter = (t: Token): void => {
    if (++depth > MAX_DEPTH) throw new ParseFailure({ code: 'tooDeep', at: t.at, length: t.length || undefined, params: { max: MAX_DEPTH } })
  }
  const expect = (op: string): Token => (isOp(peek(), op) ? next() : fail(peek()))

  const or = (): ExprNode => {
    let left = and()
    while (isWord(peek(), 'or') || isOp(peek(), '||')) {
      const t = next()
      left = { kind: 'binary', op: 'or', left, right: and(), at: t.at }
    }
    return left
  }
  const and = (): ExprNode => {
    let left = not()
    while (isWord(peek(), 'and') || isOp(peek(), '&&')) {
      const t = next()
      left = { kind: 'binary', op: 'and', left, right: not(), at: t.at }
    }
    return left
  }
  const not = (): ExprNode => {
    const t = peek()
    if (isWord(t, 'not') || isOp(t, '!')) {
      next()
      enter(t)
      const arg = not()
      depth--
      return { kind: 'unary', op: 'not', arg, at: t.at }
    }
    return cmp()
  }
  const cmp = (): ExprNode => {
    const left = add()
    const t = peek()
    if (t.type !== 'op' || !CMP.has(t.value)) return left
    next()
    const node: ExprNode = { kind: 'binary', op: t.value as BinaryOp, left, right: add(), at: t.at }
    const after = peek()
    if (after.type === 'op' && CMP.has(after.value)) fail(after)
    return node
  }
  const add = (): ExprNode => {
    let left = mul()
    while (isOp(peek(), '+', '-')) {
      const t = next()
      left = { kind: 'binary', op: t.value as BinaryOp, left, right: mul(), at: t.at }
    }
    return left
  }
  const mul = (): ExprNode => {
    let left = unary()
    while (isOp(peek(), '*', '/', '%')) {
      const t = next()
      left = { kind: 'binary', op: t.value as BinaryOp, left, right: unary(), at: t.at }
    }
    return left
  }
  const unary = (): ExprNode => {
    const t = peek()
    if (isOp(t, '-')) {
      next()
      enter(t)
      const arg = unary()
      depth--
      return { kind: 'unary', op: '-', arg, at: t.at }
    }
    return pow()
  }
  const pow = (): ExprNode => {
    const base = primary()
    const t = peek()
    if (!isOp(t, '^')) return base
    next()
    enter(t)
    const right = unary()
    depth--
    return { kind: 'binary', op: '^', left: base, right, at: t.at }
  }
  const primary = (): ExprNode => {
    const t = next()
    switch (t.type) {
      case 'number':
        return { kind: 'number', value: t.value, at: t.at }
      case 'string':
        return { kind: 'string', value: t.value, at: t.at }
      case 'keyword':
        if (t.value === 'true' || t.value === 'false') return { kind: 'bool', value: t.value === 'true', at: t.at }
        if (t.value === 'null') return { kind: 'null', at: t.at }
        return fail(t)
      case 'ref':
        return t.field === undefined ? { kind: 'ref', ref: t.value, at: t.at, length: t.length } : { kind: 'ref', ref: t.value, field: t.field, at: t.at, length: t.length }
      case 'field':
        return { kind: 'field', name: t.value, at: t.at, length: t.length }
      case 'ident': {
        if (!isOp(peek(), '(')) return { kind: 'field', name: t.value, at: t.at, length: t.length }
        enter(next())
        const args: ExprNode[] = []
        if (!isOp(peek(), ')')) {
          args.push(or())
          while (isOp(peek(), ',')) {
            next()
            args.push(or())
          }
        }
        expect(')')
        depth--
        return { kind: 'call', name: t.value, args, at: t.at, length: t.length }
      }
      case 'op':
        if (t.value === '(') {
          enter(t)
          const inner = or()
          expect(')')
          depth--
          return inner
        }
        return fail(t)
      default:
        return fail(t)
    }
  }

  const ast = or()
  if (peek().type !== 'end') fail(peek())
  return ast
}

const infoOf = (ast: ExprNode): ExprInfo => {
  const refs = new Set<string>()
  const fields = new Set<string>()
  const functions = new Set<string>()
  const walk = (node: ExprNode): void => {
    switch (node.kind) {
      case 'ref':
        refs.add(node.ref)
        break
      case 'field':
        fields.add(node.name)
        break
      case 'call':
        functions.add(node.name)
        node.args.forEach(walk)
        break
      case 'unary':
        walk(node.arg)
        break
      case 'binary':
        walk(node.left)
        walk(node.right)
        break
      default:
        break
    }
  }
  walk(ast)
  return { refs: [...refs], fields: [...fields], functions: [...functions] }
}

export type Parsed = { ast: ExprNode; info: ExprInfo } | { raw: RawError }

const parseUncached = (source: string): Parsed => {
  if (source.length > MAX_LENGTH) return { raw: { code: 'tooLong', at: MAX_LENGTH, params: { max: MAX_LENGTH } } }
  try {
    const ast = parseTokens(source, tokenize(source))
    return { ast, info: infoOf(ast) }
  } catch (e) {
    if (e instanceof ParseFailure) return { raw: e.error }
    // Defensive: a pathological input that still overflows the stack is reported as too deep.
    return { raw: { code: 'tooDeep', at: 0, params: { max: MAX_DEPTH } } }
  }
}

const CACHE_SIZE = 256
const cache = new Map<string, Parsed>()

/** Parse of `source`, cached (LRU of 256 sources). The returned AST is shared: never mutate it. */
export const parseCached = (source: string): Parsed => {
  const hit = cache.get(source)
  if (hit) {
    cache.delete(source)
    cache.set(source, hit)
    return hit
  }
  const parsed = parseUncached(source)
  cache.set(source, parsed)
  if (cache.size > CACHE_SIZE) cache.delete(cache.keys().next().value!)
  return parsed
}
