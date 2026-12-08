// Context checks of a parsed expression (references, fields, functions, arities), in source order: the first problem wins.

import { t } from '../../i18n/i18n'
import { FUNCTION_BY_NAME } from './functions'
import type { ExprContext, ExprError, ExprNode } from './index'
import type { RawError } from './lexer'

/** The user-facing error of a raw one (translated now, so cached parses follow the UI language). */
export const toExprError = (raw: RawError): ExprError => {
  const key = raw.code === 'syntax' && raw.params?.token === undefined ? 'dashexpr.error.syntaxEnd' : `dashexpr.error.${raw.code}`
  return { code: raw.code, message: t(key, raw.params), at: raw.at, ...(raw.length !== undefined ? { length: raw.length } : {}) }
}

const arityText = (min: number, max: number | null): string => (max === null ? `${min}+` : min === max ? String(min) : `${min}–${max}`)

/** Whether `from` reaches `target` through `dependencies` (expression queries referencing other queries). */
const reaches = (from: string, target: string, dependencies: Readonly<Record<string, readonly string[]>>): boolean => {
  const seen = new Set<string>()
  const stack = [from]
  while (stack.length > 0) {
    const ref = stack.pop()!
    if (ref === target) return true
    if (seen.has(ref)) continue
    seen.add(ref)
    for (const d of dependencies[ref] ?? []) stack.push(d)
  }
  return false
}

export const checkAst = (ast: ExprNode, context: ExprContext): RawError | null => {
  const visit = (node: ExprNode): RawError | null => {
    switch (node.kind) {
      case 'ref': {
        const span = { at: node.at, length: node.length }
        if (context.kind === 'row') return { code: 'refInRow', ...span, params: { name: `$${node.ref}` } }
        if (context.self !== undefined && node.ref === context.self) return { code: 'cycle', ...span, params: { name: `$${node.ref}` } }
        if (!context.refs.includes(node.ref)) return { code: 'unknownRef', ...span, params: { name: `$${node.ref}` } }
        if (context.self !== undefined && context.dependencies && reaches(node.ref, context.self, context.dependencies)) return { code: 'cycle', ...span, params: { name: `$${node.ref}` } }
        return null
      }
      case 'field':
        if (context.kind === 'query') return { code: 'fieldInQuery', at: node.at, length: node.length, params: { name: node.name } }
        if (context.fields && !context.fields.includes(node.name)) return { code: 'unknownField', at: node.at, length: node.length, params: { name: node.name } }
        return null
      case 'call': {
        const fn = FUNCTION_BY_NAME.get(node.name)
        if (!fn) return { code: 'unknownFunction', at: node.at, length: node.length, params: { name: node.name } }
        if (node.args.length < fn.minArgs || (fn.maxArgs !== null && node.args.length > fn.maxArgs)) {
          return { code: 'arity', at: node.at, length: node.length, params: { name: node.name, expected: arityText(fn.minArgs, fn.maxArgs), count: node.args.length } }
        }
        for (const a of node.args) {
          const e = visit(a)
          if (e) return e
        }
        return null
      }
      case 'unary':
        return visit(node.arg)
      case 'binary':
        return visit(node.left) ?? visit(node.right)
      default:
        return null
    }
  }
  return visit(ast)
}
