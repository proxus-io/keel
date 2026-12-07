import { z } from 'zod'
import type { EntityMeta, MemberMeta } from '../api/types'
import { t } from '../i18n/i18n'
import { isEditable, type FormMode } from '../model'
import { isValidTimeZone } from '../i18n/zone'
import { CALENDAR_NAME } from '../calendar/calendarModel'

const INT32_MIN = -2147483648
const INT32_MAX = 2147483647
const GUID = /^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$/
const DATE = /^\d{4}-\d{2}-\d{2}$/

/** Client-side validation texts in the current UI locale (getters: read when a schema is built). */
export const messages = {
  get required() {
    return t('validation.required')
  },
  maxLength: (n: number) => t('validation.maxLength', { n }),
  min: (n: number) => t('validation.min', { n }),
  max: (n: number) => t('validation.max', { n }),
  get integer() {
    return t('validation.integer')
  },
  scale: (n: number) => t('validation.scale', { n }),
  precision: (n: number) => t('validation.precision', { n }),
  get guid() {
    return t('validation.guid')
  },
  get date() {
    return t('validation.date')
  },
  get dateTime() {
    return t('validation.dateTime')
  },
  get json() {
    return t('validation.json')
  },
  get enumValue() {
    return t('validation.enumValue')
  },
  get timeZone() {
    return t('validation.timeZone')
  },
  get calendarName() {
    return t('validation.calendarName')
  },
}

/** Number of decimal places of a finite number as written in JSON (no float noise: uses the shortest round-trip text). */
export const decimalPlaces = (n: number): number => {
  const text = String(n)
  const exp = /e([+-]\d+)$/i.exec(text)
  const [mantissa] = text.split(/e/i)
  const frac = mantissa?.split('.')[1]?.length ?? 0
  return Math.max(0, frac - (exp ? Number(exp[1]) : 0))
}

const integerDigits = (n: number): number => (Math.abs(Math.trunc(n)) === 0 ? 0 : String(Math.abs(Math.trunc(n))).length)

const withRange = (schema: z.ZodNumber, member: MemberMeta): z.ZodNumber => {
  let s = schema
  if (member.rangeMin !== undefined) s = s.min(member.rangeMin, messages.min(member.rangeMin))
  if (member.rangeMax !== undefined) s = s.max(member.rangeMax, messages.max(member.rangeMax))
  return s
}

const nullableIfAllowed = (schema: z.ZodType, member: MemberMeta): z.ZodType =>
  member.nullable ? schema.nullable() : schema.nullable().refine((v) => v !== null, { message: messages.required })

/**
 * Zod schema of one member's FORM value (see formValues.ts) built from meta: required, maxLength, ranges, decimal
 * precision/scale, enum values, GUID/date formats and JSON syntax. Mirrors the server's EntityBodyReader rules.
 */
export const memberSchema = (member: MemberMeta): z.ZodType => {
  switch (member.dataType) {
    case 'string': {
      let s = z.string()
      if (member.maxLength !== undefined) s = s.max(member.maxLength, messages.maxLength(member.maxLength))
      const base = member.required ? s.regex(/\S/, messages.required) : s
      // `[TimeZone]`: an IANA zone the browser knows (empty = none); `[WorkCalendar]`: a calendar name (empty = the default calendar).
      if (member.timeZone) return base.refine((v) => v === '' || isValidTimeZone(v), { message: messages.timeZone })
      if (member.workCalendar) return base.refine((v) => v === '' || CALENDAR_NAME.test(v), { message: messages.calendarName })
      return base
    }
    case 'int32':
      return nullableIfAllowed(withRange(z.number().int(messages.integer).min(INT32_MIN).max(INT32_MAX), member), member)
    case 'int64':
      return nullableIfAllowed(withRange(z.number().int(messages.integer).min(Number.MIN_SAFE_INTEGER).max(Number.MAX_SAFE_INTEGER), member), member)
    case 'double':
      return nullableIfAllowed(withRange(z.number(), member), member)
    case 'decimal': {
      const scale = member.scale ?? 4
      const precision = member.precision ?? 18
      const s = withRange(z.number(), member)
        .refine((n) => decimalPlaces(n) <= scale, { message: messages.scale(scale) })
        .refine((n) => integerDigits(n) <= precision - scale, { message: messages.precision(precision - scale) })
      return nullableIfAllowed(s, member)
    }
    case 'boolean':
      // `bool?`: null is a value of its own ("not answered"), unless [Required].
      if (!member.nullable) return z.boolean()
      return member.required ? z.boolean().nullable().refine((v) => v !== null, { message: messages.required }) : z.boolean().nullable()
    case 'enum': {
      const values = (member.enumValues ?? []).map((v) => v.value)
      const s = z.number().refine((n) => values.includes(n), { message: messages.enumValue })
      return nullableIfAllowed(s, member)
    }
    case 'guid': {
      const s = z.string().regex(GUID, messages.guid)
      return member.nullable && !member.required
        ? z.union([s, z.literal('')]).nullable()
        : nullableIfAllowed(s, member)
    }
    case 'date': {
      const s = z.string().regex(DATE, messages.date).refine((v) => !Number.isNaN(Date.parse(v)), { message: messages.date })
      return member.nullable ? z.union([s, z.literal('')]).nullable() : nullableIfAllowed(s, member)
    }
    case 'dateTime': {
      const s = z.string().refine((v) => !Number.isNaN(Date.parse(v)), { message: messages.dateTime })
      return member.nullable ? z.union([s, z.literal('')]).nullable() : nullableIfAllowed(s, member)
    }
    case 'json': {
      const s = z.string().refine(
        (v) => {
          if (v.trim() === '') return member.nullable
          try {
            JSON.parse(v)
            return true
          } catch {
            return false
          }
        },
        { message: messages.json },
      )
      return s
    }
  }
}

/**
 * Schema of a detail form: every member editable in `mode` is validated; other members pass through unchanged (they are
 * read-only, hidden or server-assigned and never sent).
 */
export const entityFormSchema = (entity: EntityMeta, mode: FormMode, members: readonly MemberMeta[] = entity.members) => {
  const shape: Record<string, z.ZodType> = {}
  for (const member of members) {
    if (isEditable(entity, member, mode)) shape[member.name] = memberSchema(member)
  }
  return z.looseObject(shape)
}
