// Code input of dashboard expressions: a transparent textarea over a highlighted <pre> (same metrics, so the caret sits on the colored
// text), the engine's check debounced with the offending span underlined, autocomplete of refs / fields / functions, and a functions
// menu inserting snippets. One component for both contexts (expression queries and row expressions of transformations).

import { ActionIcon, Box, Group, Menu, Popover, ScrollArea, Text, Tooltip, UnstyledButton } from '@mantine/core'
import { useDebouncedValue } from '@mantine/hooks'
import { IconMathFunction } from '@tabler/icons-react'
import { useEffect, useId, useLayoutEffect, useRef, useState, type CSSProperties, type KeyboardEvent, type ReactNode } from 'react'
import { t } from '../../../i18n/i18n'
import { checkExpression, FUNCTIONS, type ExprContext, type ExprError, type ExprFunction } from '../../expr'
import {
  applyCompletion, completionAt, completionItems, insertAt, tokenize, type CompletionItem, type CompletionSources, type TokenKind,
} from '../model/expressions'
import { safely } from './usePreviewResults'

const CHECK_DEBOUNCE_MS = 200
const GROUPS: ExprFunction['group'][] = ['math', 'logic', 'reduce', 'series']

const COLORS: Partial<Record<TokenKind, string>> = {
  number: 'light-dark(var(--mantine-color-orange-8), var(--mantine-color-orange-3))',
  string: 'light-dark(var(--mantine-color-green-8), var(--mantine-color-green-3))',
  ref: 'light-dark(var(--mantine-color-violet-8), var(--mantine-color-violet-3))',
  field: 'light-dark(var(--mantine-color-teal-8), var(--mantine-color-teal-3))',
  function: 'light-dark(var(--mantine-color-blue-8), var(--mantine-color-blue-3))',
  keyword: 'light-dark(var(--mantine-color-grape-8), var(--mantine-color-grape-3))',
  operator: 'var(--mantine-color-text)',
  punct: 'var(--mantine-color-text)',
  unknown: 'var(--mantine-color-red-text)',
}

const TEXT: CSSProperties = {
  fontFamily: 'var(--mantine-font-family-monospace)',
  fontSize: 13,
  lineHeight: 1.5,
  padding: '5px 9px',
  margin: 0,
  whiteSpace: 'pre-wrap',
  overflowWrap: 'anywhere',
  wordBreak: 'normal',
  letterSpacing: 'normal',
  tabSize: 2,
}

const UNDERLINE: CSSProperties = { textDecoration: 'underline wavy var(--mantine-color-red-filled)', textDecorationSkipInk: 'none', textUnderlineOffset: 3 }

/** Highlighted segments of `value`, the [from, to) span of `error` underlined (one character, or a marker at the end). */
function Highlighted({ value, context, error }: { value: string; context: ExprContext['kind']; error: ExprError | null }) {
  const from = error ? Math.min(error.at, value.length) : -1
  const to = error ? Math.max(from + (error.length || 1), from + 1) : -1
  const parts: ReactNode[] = []
  for (const tok of tokenize(value, context)) {
    const cuts = [tok.start, tok.start + tok.text.length, from, to].filter((c) => c >= tok.start && c <= tok.start + tok.text.length)
    const points = [...new Set(cuts)].sort((a, b) => a - b)
    for (let i = 0; i < points.length - 1; i++) {
      const a = points[i]!
      const b = points[i + 1]!
      const bad = a >= from && b <= to
      parts.push(
        <span key={`${a}`} style={{ color: COLORS[tok.kind], ...(bad ? UNDERLINE : null) }}>{value.slice(a, b)}</span>,
      )
    }
  }
  if (error && from >= value.length) parts.push(<span key="end" style={UNDERLINE}>{' '}</span>)
  return <>{parts}{'\n'}</>
}

export interface ExpressionInputProps {
  value: string
  onChange: (value: string) => void
  /** Check context: query (expression queries, $refs) or row (transformations, bare fields). */
  context: ExprContext
  /** Other queries of the widget for `$` completion. */
  refs?: CompletionSources['refs']
  /** Fields of the input frames (row context). */
  fields?: CompletionSources['fields']
  /** Fields of each query for `$A.` completion. */
  refFields?: CompletionSources['refFields']
  label?: ReactNode
  description?: ReactNode
  placeholder?: string
  /** Enter inserts a line break (else Enter is ignored outside the suggestion list). */
  multiline?: boolean
  testId?: string
}

export function ExpressionInput({ value, onChange, context, refs, fields, refFields, label, description, placeholder, multiline, testId }: ExpressionInputProps) {
  const id = useId()
  const textarea = useRef<HTMLTextAreaElement>(null)
  const pendingCaret = useRef<number | null>(null)
  const [focused, setFocused] = useState(false)
  const [items, setItems] = useState<CompletionItem[]>([])
  const [active, setActive] = useState(0)
  const [debounced] = useDebouncedValue(value, CHECK_DEBOUNCE_MS)
  const error = debounced.trim() ? safely(() => checkExpression(debounced, context), null) : null
  const current = debounced === value ? error : null
  const sources: CompletionSources = { functions: safely(() => FUNCTIONS, []), refs, fields, refFields }
  const open = focused && items.length > 0

  useLayoutEffect(() => {
    const el = textarea.current
    if (el && pendingCaret.current !== null) {
      el.setSelectionRange(pendingCaret.current, pendingCaret.current)
      pendingCaret.current = null
    }
  }, [value])
  useEffect(() => {
    if (open) document.getElementById(`${id}-opt-${active}`)?.scrollIntoView({ block: 'nearest' })
  }, [open, active, id])

  const suggest = (text: string, caret: number, force = false) => {
    const c = completionAt(text, caret, context.kind, force)
    const next = c ? completionItems(c, sources, text) : []
    setItems(next)
    setActive(0)
  }
  const replace = (next: { value: string; caret: number }) => {
    pendingCaret.current = next.caret
    onChange(next.value)
    setItems([])
    textarea.current?.focus()
  }
  const accept = (item: CompletionItem) => replace(applyCompletion(value, item))
  const insertSnippet = (fn: ExprFunction) => {
    const el = textarea.current
    const start = el?.selectionStart ?? value.length
    const end = el?.selectionEnd ?? value.length
    const selected = value.slice(start, end)
    replace(insertAt(value, start, end, `${fn.name}(${selected})`, selected ? fn.name.length + selected.length + 2 : fn.name.length + 1))
  }

  const onKeyDown = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (open) {
      if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
        e.preventDefault()
        const delta = e.key === 'ArrowDown' ? 1 : -1
        setActive((a) => (a + delta + items.length) % items.length)
        return
      }
      if (e.key === 'Enter' || e.key === 'Tab') {
        e.preventDefault()
        accept(items[active] ?? items[0]!)
        return
      }
      if (e.key === 'Escape') {
        e.preventDefault()
        e.stopPropagation()
        setItems([])
        return
      }
    }
    if (e.key === ' ' && (e.ctrlKey || e.metaKey)) {
      e.preventDefault()
      suggest(value, e.currentTarget.selectionStart, true)
      return
    }
    if (e.key === 'Enter' && !multiline) e.preventDefault()
  }

  const errorId = `${id}-error`
  const listId = `${id}-list`
  return (
    <Box>
      <Group justify="space-between" gap={4} wrap="nowrap" mb={2}>
        {label ? <Text component="label" htmlFor={id} fz="xs" fw={500}>{label}</Text> : <span />}
        <FunctionsMenu onPick={insertSnippet} />
      </Group>
      {description ? <Text fz="xs" c="dimmed" mb={4}>{description}</Text> : null}
      <Popover opened={open} position="bottom-start" width={340} shadow="md" trapFocus={false} returnFocus={false} withinPortal offset={2}>
        <Popover.Target>
          <Box pos="relative" style={{
            border: `1px solid ${error ? 'var(--mantine-color-error)' : focused ? 'var(--mantine-primary-color-filled)' : 'var(--mantine-color-default-border)'}`,
            borderRadius: 'var(--mantine-radius-sm)', background: 'var(--mantine-color-default)', minHeight: 32,
          }}>
            <pre aria-hidden style={{ ...TEXT, color: 'var(--mantine-color-text)', pointerEvents: 'none', minHeight: 30 }}>
              {value ? <Highlighted value={value} context={context.kind} error={current} /> : <span style={{ color: 'var(--mantine-color-placeholder)' }}>{placeholder ?? ' '}</span>}
            </pre>
            <textarea ref={textarea} id={id} value={value} spellCheck={false} autoCapitalize="off" autoComplete="off" autoCorrect="off" rows={1}
              role="combobox" aria-expanded={open} aria-controls={open ? listId : undefined} aria-autocomplete="list"
              aria-activedescendant={open ? `${id}-opt-${active}` : undefined} aria-invalid={!!error} aria-describedby={error ? errorId : undefined}
              aria-label={typeof label === 'string' ? label : t('dashbuild.expr.expression')} data-testid={testId ?? 'keel-dashbuild-expression-input'}
              onChange={(e) => {
                onChange(e.currentTarget.value)
                suggest(e.currentTarget.value, e.currentTarget.selectionStart)
              }}
              onKeyDown={onKeyDown}
              onClick={() => setItems([])}
              onFocus={() => setFocused(true)}
              onBlur={() => {
                setFocused(false)
                setItems([])
              }}
              style={{
                ...TEXT, position: 'absolute', inset: 0, width: '100%', height: '100%', resize: 'none', overflow: 'hidden', border: 0, outline: 'none',
                background: 'transparent', color: 'transparent', caretColor: 'var(--mantine-color-text)',
              }} />
          </Box>
        </Popover.Target>
        <Popover.Dropdown p={4}>
          <ScrollArea.Autosize mah={260} type="auto">
            <div role="listbox" id={listId} aria-label={t('dashbuild.expr.suggestions')} data-testid="keel-dashbuild-expression-suggestions">
              {items.map((item, i) => {
                const header = item.group && item.group !== items[i - 1]?.group ? item.group : undefined
                return (
                  <div key={item.key}>
                    {header ? <Text fz={10} fw={600} c="dimmed" tt="uppercase" px={6} pt={i ? 6 : 2} pb={2}>{t(`dashexpr.group.${header}`)}</Text> : null}
                    <UnstyledButton id={`${id}-opt-${i}`} role="option" aria-selected={i === active} tabIndex={-1} w="100%" px={6} py={3}
                      onMouseDown={(e) => e.preventDefault()} onClick={() => accept(item)} onMouseEnter={() => setActive(i)}
                      style={{ borderRadius: 'var(--mantine-radius-xs)', background: i === active ? 'var(--mantine-color-default-hover)' : undefined, display: 'block' }}>
                      <Group gap={8} wrap="nowrap" justify="space-between">
                        <Text fz="xs" ff="monospace" fw={600} c={item.kind === 'ref' ? 'violet' : item.kind === 'field' ? 'teal' : 'blue'} style={{ whiteSpace: 'nowrap' }}>
                          {item.kind === 'function' ? item.detail : item.label}
                        </Text>
                        {item.kind !== 'function' && item.detail ? <Text fz={11} c="dimmed" truncate="end">{item.detail}</Text> : null}
                      </Group>
                      {item.kind === 'function' ? <Text fz={11} c="dimmed" lineClamp={2}>{t(`dashexpr.fn.${item.label}`)}</Text> : null}
                    </UnstyledButton>
                  </div>
                )
              })}
            </div>
          </ScrollArea.Autosize>
        </Popover.Dropdown>
      </Popover>
      {error ? <Text id={errorId} fz="xs" c="red" mt={4} role="alert" data-testid="keel-dashbuild-expression-error">{error.message}</Text> : null}
    </Box>
  )
}

/** The functions catalog by group; picking one inserts a snippet (around the selection, if any). */
function FunctionsMenu({ onPick }: { onPick: (fn: ExprFunction) => void }) {
  const functions = safely(() => FUNCTIONS, [])
  return (
    <Menu position="bottom-end" width={320} shadow="md" withinPortal returnFocus={false}>
      <Menu.Target>
        <Tooltip label={t('dashbuild.expr.functions')}>
          <ActionIcon size="sm" variant="subtle" aria-label={t('dashbuild.expr.functions')} data-testid="keel-dashbuild-expression-functions" disabled={functions.length === 0}>
            <IconMathFunction size={14} />
          </ActionIcon>
        </Tooltip>
      </Menu.Target>
      <Menu.Dropdown>
        <ScrollArea.Autosize mah={320} type="auto">
          {GROUPS.map((group) => {
            const inGroup = functions.filter((f) => f.group === group)
            return inGroup.length ? (
              <div key={group}>
                <Menu.Label>{t(`dashexpr.group.${group}`)}</Menu.Label>
                {inGroup.map((fn) => (
                  <Menu.Item key={fn.name} onClick={() => onPick(fn)} py={4}>
                    <Text fz="xs" ff="monospace" fw={600}>{fn.name}({fn.args})</Text>
                    <Text fz={11} c="dimmed">{t(`dashexpr.fn.${fn.name}`)}</Text>
                  </Menu.Item>
                ))}
              </div>
            ) : null
          })}
        </ScrollArea.Autosize>
      </Menu.Dropdown>
    </Menu>
  )
}
