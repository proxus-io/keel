// Tokens of dashboard expressions (grammar: index.ts). Lexing never throws: a bad character ends the stream with an `error` token,
// which the parser raises only when it reaches it (so a parse error further left wins: the leftmost error is reported).

import type { ExprErrorCode } from './index'

/** An error before translation (the message is built when it is returned, so cached parses follow the current UI language). */
export interface RawError {
  code: ExprErrorCode
  at: number
  length?: number
  params?: Record<string, string | number>
}

export type Token =
  | { type: 'number'; value: number; at: number; length: number }
  | { type: 'string'; value: string; at: number; length: number }
  | { type: 'ident'; value: string; at: number; length: number }
  | { type: 'keyword'; value: 'and' | 'or' | 'not' | 'true' | 'false' | 'null'; at: number; length: number }
  | { type: 'field'; value: string; at: number; length: number }
  | { type: 'ref'; value: string; field?: string; at: number; length: number }
  | { type: 'op'; value: string; at: number; length: number }
  | { type: 'end'; value: ''; at: number; length: 0 }
  | { type: 'error'; value: ''; at: number; length: 0; error: RawError }

const KEYWORDS = new Set(['and', 'or', 'not', 'true', 'false', 'null'])
const OPERATORS = ['==', '!=', '<=', '>=', '&&', '||', '<', '>', '!', '+', '-', '*', '/', '%', '^', '(', ')', ',']
const ESCAPES: Record<string, string> = { '\\': '\\', '"': '"', "'": "'", n: '\n', t: '\t' }

const isDigit = (c: string | undefined): boolean => c !== undefined && c >= '0' && c <= '9'
const isIdentStart = (c: string | undefined): boolean => c !== undefined && ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || c === '_')
const isIdentPart = (c: string | undefined): boolean => isIdentStart(c) || isDigit(c)
const isSpace = (c: string | undefined): boolean => c === ' ' || c === '\t' || c === '\n' || c === '\r'

export const syntaxAt = (source: string, at: number): RawError =>
  at >= source.length ? { code: 'syntax', at: source.length } : { code: 'syntax', at, length: 1, params: { token: source[at]! } }

/** Tokens of `source`, ending with an `end` token at source.length, or with an `error` token at the first bad character. */
export const tokenize = (source: string): Token[] => {
  const tokens: Token[] = []
  const error = lex(source, tokens)
  if (error) tokens.push({ type: 'error', value: '', at: error.at, length: 0, error })
  return tokens
}

/** Appends the tokens of `source` to `tokens` (with the final `end` token); returns the error at the first bad character. */
const lex = (source: string, tokens: Token[]): RawError | null => {
  let i = 0
  const n = source.length
  const ident = (from: number): number => {
    let j = from
    while (isIdentPart(source[j])) j++
    return j
  }
  const string = (from: number): { value: string; end: number } | RawError => {
    const quote = source[from]!
    let value = ''
    let j = from + 1
    while (j < n) {
      const c = source[j]!
      if (c === quote) return { value, end: j + 1 }
      if (c === '\\') {
        const e = ESCAPES[source[j + 1] ?? '']
        if (e === undefined) return syntaxAt(source, j)
        value += e
        j += 2
        continue
      }
      value += c
      j++
    }
    return { code: 'syntax', at: from, length: 1, params: { token: quote } }
  }
  while (i < n) {
    const c = source[i]!
    if (isSpace(c)) {
      i++
      continue
    }
    const at = i
    if (isDigit(c)) {
      let j = i
      while (isDigit(source[j])) j++
      if (source[j] === '.' && isDigit(source[j + 1])) {
        j++
        while (isDigit(source[j])) j++
      }
      if ((source[j] === 'e' || source[j] === 'E') && (isDigit(source[j + 1]) || ((source[j + 1] === '+' || source[j + 1] === '-') && isDigit(source[j + 2])))) {
        j += source[j + 1] === '+' || source[j + 1] === '-' ? 2 : 1
        while (isDigit(source[j])) j++
      }
      tokens.push({ type: 'number', value: Number(source.slice(i, j)), at, length: j - i })
      i = j
      continue
    }
    if (isIdentStart(c)) {
      const j = ident(i)
      const word = source.slice(i, j)
      tokens.push(KEYWORDS.has(word) ? { type: 'keyword', value: word as 'and', at, length: j - i } : { type: 'ident', value: word, at, length: j - i })
      i = j
      continue
    }
    if (c === '"' || c === "'") {
      const s = string(i)
      if ('code' in s) return s
      tokens.push({ type: 'string', value: s.value, at, length: s.end - i })
      i = s.end
      continue
    }
    if (c === '[') {
      const close = source.indexOf(']', i + 1)
      if (close < 0 || close === i + 1) return { code: 'syntax', at, length: 1, params: { token: '[' } }
      tokens.push({ type: 'field', value: source.slice(i + 1, close), at, length: close + 1 - i })
      i = close + 1
      continue
    }
    if (c === '$') {
      if (!isIdentStart(source[i + 1])) return syntaxAt(source, i)
      const j = ident(i + 1)
      const ref = source.slice(i + 1, j)
      // Optional field selector, touching the ref: .IDENT or ["name"].
      if (source[j] === '.') {
        const m = j + 1
        if (!isIdentStart(source[m])) return syntaxAt(source, j)
        const end = ident(m)
        tokens.push({ type: 'ref', value: ref, field: source.slice(m, end), at, length: end - i })
        i = end
        continue
      }
      if (source[j] === '[') {
        const m = j + 1
        if (source[m] !== '"' && source[m] !== "'") return syntaxAt(source, j)
        const s = string(m)
        if ('code' in s) return s
        if (source[s.end] !== ']') return syntaxAt(source, s.end)
        tokens.push({ type: 'ref', value: ref, field: s.value, at, length: s.end + 1 - i })
        i = s.end + 1
        continue
      }
      tokens.push({ type: 'ref', value: ref, at, length: j - i })
      i = j
      continue
    }
    const op = OPERATORS.find((o) => source.startsWith(o, i))
    if (!op) return syntaxAt(source, i)
    tokens.push({ type: 'op', value: op, at, length: op.length })
    i += op.length
  }
  tokens.push({ type: 'end', value: '', at: n, length: 0 })
  return null
}
