import { Alert, List, Loader, Stack, Text, TextInput } from '@mantine/core'
import { IconSparkles } from '@tabler/icons-react'
import { useEffect, useRef, useState } from 'react'
import { AI_TEXT_MAX, suggestFilter } from '../../../api/aiApi'
import { errorMessage } from '../../../api/client'
import { useMeta } from '../../../api/hooks'
import { useObjectSets } from '../../../api/objectSetsApi'
import { setChoices } from '../../../objectSets/objectSetModel'
import { useKeel } from '../../../context'
import { currentLocale, currentTimeZone, t } from '../../../i18n/i18n'
import { registerPaletteCommands } from '../../../shell/palette/paletteCommands'
import { AdvancedFilterDialog, type AdvancedFilterProps } from './AdvancedFilter'
import { filterScope } from './filterScope'
import { criteriaToFilter } from './fromCriteria'
import { filterFields, type FilterGroup } from './filterTree'

interface Suggestion {
  group: FilterGroup
  explanation: string
  warnings: string[]
}

const timeZone = (): string | undefined => {
  try {
    return currentTimeZone() ?? Intl.DateTimeFormat().resolvedOptions().timeZone
  } catch {
    return currentTimeZone()
  }
}

/**
 * "Ask" field of a list toolbar (meta `ai.filter`): the user describes a filter in their own words, the server suggests conditions
 * (`POST /api/ai/filter/{entity}`, validated for the user) and the advanced filter builder opens pre-filled with them, the explanation
 * and any warnings. Nothing is applied until the user presses Apply there; the suggestion then replaces the advanced filter. Also
 * reachable from the command palette ("Filter with AI…") while the list is shown.
 */
export function AiFilterInput({ entity, onChange, value }: AdvancedFilterProps) {
  const { client, user } = useKeel()
  const meta = useMeta().data
  const input = useRef<HTMLInputElement>(null)
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [suggestion, setSuggestion] = useState<Suggestion | null>(null)
  const abort = useRef<AbortController | null>(null)
  const enabled = !!meta?.ai?.filter && filterFields(entity).length > 0
  const setNames = setChoices(useObjectSets(entity.id, enabled).data?.sets, entity.id)

  useEffect(() => {
    if (!enabled) return undefined
    return registerPaletteCommands(() => [
      {
        id: `ai-filter:${entity.id}`,
        label: t('ai.paletteCommand'),
        description: entity.caption,
        keywords: ['ai', 'ask', 'filter', 'natural language'],
        run: () => window.setTimeout(() => input.current?.focus(), 50),
      },
    ])
  }, [enabled, entity.id, entity.caption])
  useEffect(() => () => abort.current?.abort(), [])

  if (!enabled) return null

  const ask = async () => {
    const description = text.trim()
    if (!description || busy) return
    abort.current?.abort()
    const controller = (abort.current = new AbortController())
    setBusy(true)
    setError(null)
    try {
      const result = await suggestFilter(client, entity.id, { text: description, locale: currentLocale(), timeZone: timeZone() }, controller.signal)
      const decoded = criteriaToFilter(result.criteria, filterFields(entity), {
        userId: user?.id,
        meLabel: t('ai.me'),
        scope: filterScope(meta, entity),
        setCaption: (name) => setNames.find((s) => s.name === name)?.caption,
      })
      if (!decoded.group) {
        setError(t('ai.nothingUsable'))
        return
      }
      const warnings = decoded.dropped > 0 ? [...result.warnings, t('ai.dropped', { count: decoded.dropped })] : result.warnings
      setSuggestion({ group: decoded.group, explanation: result.explanation, warnings })
    } catch (e) {
      if (!controller.signal.aborted) setError(errorMessage(e))
    } finally {
      if (abort.current === controller) setBusy(false)
    }
  }

  return (
    <>
      <TextInput
        ref={input}
        size="xs"
        w={260}
        maxLength={AI_TEXT_MAX}
        placeholder={t('ai.placeholder')}
        aria-label={t('ai.label', { entity: entity.caption })}
        leftSection={busy ? <Loader size={12} /> : <IconSparkles size={14} />}
        value={text}
        disabled={busy}
        error={error}
        onChange={(e) => {
          setText(e.currentTarget.value)
          if (error) setError(null)
        }}
        onKeyDown={(e) => {
          if (e.key === 'Enter') {
            e.preventDefault()
            void ask()
          }
        }}
        data-testid="keel-ai-filter"
        className="keel-ai-filter"
      />
      <AdvancedFilterDialog
        entity={entity}
        value={suggestion?.group ?? value}
        opened={!!suggestion}
        onClose={() => setSuggestion(null)}
        onChange={onChange}
        notice={
          suggestion ? (
            <Alert color="violet" variant="light" mb="sm" icon={<IconSparkles size={16} />} title={t('ai.suggested')} data-testid="keel-ai-suggestion">
              <Stack gap={4}>
                {suggestion.explanation ? <Text fz="sm">{suggestion.explanation}</Text> : null}
                {suggestion.warnings.length > 0 ? (
                  <List size="sm" data-testid="keel-ai-warnings">
                    {suggestion.warnings.map((w, i) => (
                      <List.Item key={i}>{w}</List.Item>
                    ))}
                  </List>
                ) : null}
                <Text fz="xs" c="dimmed">
                  {t('ai.review')}
                </Text>
              </Stack>
            </Alert>
          ) : null
        }
      />
    </>
  )
}
