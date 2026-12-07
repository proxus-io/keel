import type { MemberMeta, Row } from './api/types'

/**
 * Currencies of money members. A member formatted as `currency:XXX` always uses XXX; one formatted as `currency` uses its row's code
 * (`[Currency(nameof(Code))]` → `currencyMember`) or, without a row currency member, the organization's `money.currency` setting. An
 * empty or unknown code (or a row-currency value shown without its row, e.g. a footer sum over mixed currencies) is a plain number.
 */
let defaultCurrency: string | null = null

/** Sets the organization's default currency (`money.currency`; KeelProvider applies the setting). */
export const setDefaultCurrency = (code: string | null | undefined): void => {
  defaultCurrency = code && isCurrencyCode(code) ? code : null
}

/** The organization's default currency, or null. */
export const currentDefaultCurrency = (): string | null => defaultCurrency

let supported: Set<string> | null | undefined

/** Whether `code` is an ISO 4217 code the browser formats (three upper-case letters; the browser's list when it has one). */
export const isCurrencyCode = (code: unknown): code is string => {
  if (typeof code !== 'string' || !/^[A-Z]{3}$/.test(code)) return false
  if (supported === undefined) {
    const values = (Intl as { supportedValuesOf?: (key: string) => string[] }).supportedValuesOf
    try {
      supported = values ? new Set(values('currency')) : null
    } catch {
      supported = null
    }
  }
  return supported === null || supported.has(code)
}

/**
 * The currency a money member's value is shown in: the fixed code of `currency:XXX`; for `currency` the row's code (members with a
 * `currencyMember`; `row` undefined = no row known → null) or the organization's default; null = not a currency (or none applies).
 */
export const currencyOf = (member: Pick<MemberMeta, 'format' | 'currencyMember'>, row?: Row | null): string | null => {
  const format = member.format
  if (!format?.startsWith('currency')) return null
  if (format.length === 12 && format[8] === ':') return isCurrencyCode(format.slice(9)) ? format.slice(9) : null
  if (format !== 'currency') return null
  if (member.currencyMember) {
    const code = row?.[member.currencyMember]
    return isCurrencyCode(code) ? code : null
  }
  return defaultCurrency
}
