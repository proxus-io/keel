import type { KeelClient } from './client'
import type { Criteria } from './criteriaTypes'

/** `POST /api/ai/filter/{entityId}` body: the user's description; locale and IANA time zone default to the request's. */
export interface AiFilterRequest {
  text: string
  locale?: string
  timeZone?: string
}

/**
 * A filter suggested from a natural-language description. `criteria` is validated by the server for the caller (only fields the
 * advanced filter builder offers); it is shown in the builder for confirmation, never applied directly.
 */
export interface AiFilterSuggestion {
  criteria: Criteria
  explanation: string
  warnings: string[]
}

/** Max characters of a description (the server's default `Keel:Ai:MaxTextLength`). */
export const AI_TEXT_MAX = 500

/** Asks the server for a filter suggestion (404 when `meta.ai.filter` is off; 422 / 429 / 503 problems carry an `ai.*` code). */
export const suggestFilter = async (
  client: KeelClient,
  entityId: string,
  request: AiFilterRequest,
  signal?: AbortSignal,
): Promise<AiFilterSuggestion> => {
  const response = await client.send('POST', `/ai/filter/${encodeURIComponent(entityId)}`, request, signal)
  return (await response.json()) as AiFilterSuggestion
}
