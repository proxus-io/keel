// Demo regions inside source files: `#region demo:<name>` (C#) or `// #region demo:<name>` (TS), closed by `#endregion`.
// Both IDEs fold them, and the same markers work in every language the viewer shows.
const START = /^\s*(?:\/\/\s*)?#region\s+demo:([\w.-]+)\s*$/
const END = /^\s*(?:\/\/\s*)?#endregion\b/
const ANY_REGION = /^\s*(?:\/\/\s*)?#region\b/

/** Names of all demo regions in `text`, in order of appearance. */
export const regionNames = (text: string): string[] =>
  text.split(/\r?\n/).flatMap((line) => {
    const m = START.exec(line)
    return m ? [m[1]!] : []
  })

/** Removes the common leading indentation of non-empty lines. */
export const dedent = (lines: string[]): string[] => {
  const indents = lines.filter((l) => l.trim().length > 0).map((l) => /^[ \t]*/.exec(l)![0].length)
  const min = indents.length > 0 ? Math.min(...indents) : 0
  return lines.map((l) => l.slice(Math.min(min, /^[ \t]*/.exec(l)![0].length)))
}

const trimBlank = (lines: string[]): string[] => {
  let start = 0
  let end = lines.length
  while (start < end && lines[start]!.trim() === '') start++
  while (end > start && lines[end - 1]!.trim() === '') end--
  return lines.slice(start, end)
}

/**
 * The body of region `region` (dedented, marker lines of nested regions removed), or the whole file without markers when no
 * region is given. Unknown region: null.
 */
export const extract = (text: string, region?: string): string | null => {
  const lines = text.split(/\r?\n/)
  const out: string[] = []
  let depth = 0
  let inside = region === undefined
  let found = region === undefined
  for (const line of lines) {
    const start = START.exec(line)
    if (start || ANY_REGION.test(line)) {
      if (inside) depth++
      else if (start && start[1] === region) {
        inside = true
        found = true
        depth = 1
      }
      continue
    }
    if (END.test(line)) {
      if (inside && region !== undefined) {
        depth--
        if (depth === 0) {
          inside = false
          break
        }
      }
      continue
    }
    if (inside) out.push(line)
  }
  if (!found) return null
  return dedent(trimBlank(out)).join('\n')
}

/** True when every region start has a matching end. */
export const balanced = (text: string): boolean => {
  let depth = 0
  for (const line of text.split(/\r?\n/)) {
    if (ANY_REGION.test(line)) depth++
    else if (END.test(line)) {
      depth--
      if (depth < 0) return false
    }
  }
  return depth === 0
}
