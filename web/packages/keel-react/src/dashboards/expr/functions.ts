// The function catalog of dashboard expressions (names lowercase; arity checked by checkExpression; help text: dashexpr.fn.<name>).

import type { ExprFunction } from './index'

const fn = (name: string, args: string, minArgs: number, maxArgs: number | null, group: ExprFunction['group']): ExprFunction => ({ name, args, minArgs, maxArgs, group })

export const FUNCTION_LIST: readonly ExprFunction[] = [
  fn('abs', 'x', 1, 1, 'math'),
  fn('round', 'x, digits?', 1, 2, 'math'),
  fn('floor', 'x', 1, 1, 'math'),
  fn('ceil', 'x', 1, 1, 'math'),
  fn('sqrt', 'x', 1, 1, 'math'),
  fn('pow', 'x, y', 2, 2, 'math'),
  fn('log', 'x', 1, 1, 'math'),
  fn('log10', 'x', 1, 1, 'math'),
  fn('exp', 'x', 1, 1, 'math'),
  fn('clamp', 'x, lo, hi', 3, 3, 'math'),
  fn('if', 'cond, a, b', 3, 3, 'logic'),
  fn('coalesce', 'a, b, ...', 1, null, 'logic'),
  fn('isnull', 'x', 1, 1, 'logic'),
  fn('avg', 'x', 1, 1, 'reduce'),
  fn('sum', 'x', 1, 1, 'reduce'),
  fn('count', 'x', 1, 1, 'reduce'),
  fn('first', 'x', 1, 1, 'reduce'),
  fn('last', 'x', 1, 1, 'reduce'),
  fn('median', 'x', 1, 1, 'reduce'),
  fn('min', 'x, ...', 1, null, 'reduce'),
  fn('max', 'x, ...', 1, null, 'reduce'),
  fn('delta', 'x', 1, 1, 'series'),
  fn('rate', 'x', 1, 1, 'series'),
  fn('cumsum', 'x', 1, 1, 'series'),
  fn('movingavg', 'x, n', 2, 2, 'series'),
]

export const FUNCTION_BY_NAME: ReadonlyMap<string, ExprFunction> = new Map(FUNCTION_LIST.map((f) => [f.name, f]))

/** Reducers: one value per column / series (min / max only with one argument). */
export const isReducerCall = (name: string, argCount: number): boolean =>
  name === 'avg' || name === 'sum' || name === 'count' || name === 'first' || name === 'last' || name === 'median' || ((name === 'min' || name === 'max') && argCount === 1)
