// Dashboard expressions: one small, safe language for expression queries ($A / $B * 100) and row expressions of transformations
// (Price * Quantity, Value > 80). Parsed into an AST and evaluated column-wise; no eval, no property access, no loops. The server
// (src/Keel.Runtime/Dashboards/Expressions) parses and checks the same grammar when a document is saved; both sides run the shared
// vectors in tests/fixtures/dashboard-expressions.json.
//
//
// Grammar (whitespace between tokens is free; ≤ 1024 characters, nesting ≤ 64):
//   expr    := or
//   or      := and ( ('or' | '||') and )*
//   and     := not ( ('and' | '&&') not )*
//   not     := ('not' | '!') not | cmp
//   cmp     := add ( ('==' | '!=' | '<' | '<=' | '>' | '>=') add )?          (non-associative: a < b < c is a syntax error)
//   add     := mul ( ('+' | '-') mul )*
//   mul     := unary ( ('*' | '/' | '%') unary )*
//   unary   := '-' unary | pow
//   pow     := primary ( '^' unary )?                                       (right-associative: 2^3^2 = 2^9)
//   primary := NUMBER | STRING | 'true' | 'false' | 'null' | ref | field | call | '(' expr ')'
//   ref     := '$' IDENT ( '.' IDENT | '[' STRING ']' )?                       query ref, optional field selector (query context only)
//   field   := IDENT | '[' any characters but ']' ']'                         field of the frame (row context only)
//   call    := IDENT '(' ( expr ( ',' expr )* )? ')'
//   IDENT   := [A-Za-z_][A-Za-z0-9_]*          keywords (and or not true false null) are lowercase and reserved
//   NUMBER  := [0-9]+ ( '.' [0-9]+ )? ( [eE] [+-]? [0-9]+ )?
//   STRING  := '"' ... '"' | "'" ... "'"       escapes \\ \" \' \n \t
//
// Semantics: arithmetic with null is null; x / 0 and x % 0 are null; booleans count as 1 / 0 in arithmetic; `+` with a string operand
// concatenates; comparisons of null are null (falsy) except `== null` / `!= null`; and / or / not take truthiness (null = false).
// Functions (names lowercase; FUNCTIONS below is the catalog):
//   math     abs(x) round(x[, digits]) floor(x) ceil(x) sqrt(x) pow(x, y) log(x) log10(x) exp(x) clamp(x, lo, hi)
//   logic    if(cond, a, b) coalesce(a, b, ...) isnull(x)
//   reduce   avg(x) sum(x) count(x) first(x) last(x) median(x); min(x) / max(x) with one argument
//            (two or more arguments: element-wise min / max)
//   series   delta(x) (difference to the previous point) rate(x) (delta per second, needs a time index) cumsum(x) movingavg(x, n)
// Contexts: 'query' (expression queries: $refs, no bare fields) and 'row' (transformations: bare fields, no $refs).
//
// Rounding is half away from zero (round(-1.25, 1) = -1.3). `+` with a null operand is null (also for strings). cumsum treats null as 0;
// movingavg(x, n) averages the last ≤ n non-null points; delta / rate are null at the first point. A reducer in row context is the
// column's value repeated on every row (Value / sum(Value)).
// Error codes (ExprError.code), the same on the server: syntax, unknownFunction, arity, unknownRef, unknownField, refInRow,
// fieldInQuery, cycle, tooLong, tooDeep. `cycle` is reported at the first $ref through which the expression reaches itself. `at` is the character offset of the offending token (0-based), `length` its length.

import { checkAst, toExprError } from './check'
import { FUNCTION_LIST } from './functions'
import { parseCached } from './parser'

export type ExprErrorCode =
  | 'syntax'
  | 'unknownFunction'
  | 'arity'
  | 'unknownRef'
  | 'unknownField'
  | 'refInRow'
  | 'fieldInQuery'
  | 'cycle'
  | 'tooLong'
  | 'tooDeep'

export interface ExprError {
  code: ExprErrorCode
  /** Translated, user-facing. */
  message: string
  at: number
  length?: number
}

export type ExprNode =
  | { kind: 'number'; value: number; at: number }
  | { kind: 'string'; value: string; at: number }
  | { kind: 'bool'; value: boolean; at: number }
  | { kind: 'null'; at: number }
  | { kind: 'ref'; ref: string; field?: string; at: number; length: number }
  | { kind: 'field'; name: string; at: number; length: number }
  | { kind: 'call'; name: string; args: ExprNode[]; at: number; length: number }
  | { kind: 'unary'; op: '-' | 'not'; arg: ExprNode; at: number }
  | { kind: 'binary'; op: '+' | '-' | '*' | '/' | '%' | '^' | '==' | '!=' | '<' | '<=' | '>' | '>=' | 'and' | 'or'; left: ExprNode; right: ExprNode; at: number }

export interface ExprInfo {
  /** Query refs used ($A → "A"), distinct, in order of appearance. */
  refs: string[]
  /** Bare fields used, distinct. */
  fields: string[]
  functions: string[]
}

export type ExprContext = { kind: 'query'; refs: readonly string[]; self?: string; dependencies?: Readonly<Record<string, readonly string[]>> } | { kind: 'row'; fields?: readonly string[] }

export interface ExprFunction {
  name: string
  /** Argument signature for help and autocomplete, e.g. "x, digits?". */
  args: string
  minArgs: number
  /** null = unbounded. */
  maxArgs: number | null
  group: 'math' | 'logic' | 'reduce' | 'series'
}

export const FUNCTIONS: readonly ExprFunction[] = FUNCTION_LIST

export const parseExpression = (source: string): { ast: ExprNode; info: ExprInfo } | { error: ExprError } => {
  const parsed = parseCached(source)
  return 'raw' in parsed ? { error: toExprError(parsed.raw) } : parsed
}

/** Parses and checks references and arities in a context (query: refs exist, no self / cyclic reference; row: fields exist when given). */
export const checkExpression = (source: string, context: ExprContext): ExprError | null => {
  const parsed = parseCached(source)
  if ('raw' in parsed) return toExprError(parsed.raw)
  const problem = checkAst(parsed.ast, context)
  return problem ? toExprError(problem) : null
}

export { evaluateRows, findField, type RowEvalResult } from './evalRow'
export { evaluateExpressions } from './expressions'
export type { Value as ExprValue } from './values'
