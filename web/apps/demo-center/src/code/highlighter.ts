import { createShikiAdapter } from '@mantine/code-highlight'

/**
 * Shiki (MIT), fine-grained: only the core, the JavaScript regex engine (no WASM) and five grammars, all loaded lazily on the
 * first code panel. Mantine's adapter passes its own GitHub light/dark theme objects.
 */
const loadShiki = async () => {
  const [{ createHighlighterCore }, { createJavaScriptRegexEngine }, csharp, tsx, typescript, json, sql] = await Promise.all([
    import('shiki/core'),
    import('shiki/engine/javascript'),
    import('shiki/langs/csharp.mjs'),
    import('shiki/langs/tsx.mjs'),
    import('shiki/langs/typescript.mjs'),
    import('shiki/langs/json.mjs'),
    import('shiki/langs/sql.mjs'),
  ])
  return createHighlighterCore({
    themes: [],
    langs: [csharp.default, tsx.default, typescript.default, json.default, sql.default],
    engine: createJavaScriptRegexEngine(),
  })
}

export const shikiAdapter = createShikiAdapter(loadShiki)
