// Generated from src/Keel.Runtime/Text/UnicodeLowerTable.cs (PostgreSQL 18 "pg_c_utf8" lower(), Unicode 16.0): keep in sync; the
// shared vectors in tests/fixtures/fold-vectors.json are checked against this port, KeelText (C#), PostgreSQL and ClickHouse.

/** (first, last, stride, delta) runs: code points first, first+stride, .. last lowercase to cp + delta. */
const RUNS = new Int32Array([
  65, 90, 1, 32, 192, 214, 1, 32, 216, 222, 1, 32, 256, 302, 2, 1,
  304, 304, 1, -199, 306, 310, 2, 1, 313, 327, 2, 1, 330, 374, 2, 1,
  376, 376, 1, -121, 377, 381, 2, 1, 385, 385, 1, 210, 386, 388, 2, 1,
  390, 390, 1, 206, 391, 391, 1, 1, 393, 394, 1, 205, 395, 395, 1, 1,
  398, 398, 1, 79, 399, 399, 1, 202, 400, 400, 1, 203, 401, 401, 1, 1,
  403, 403, 1, 205, 404, 404, 1, 207, 406, 406, 1, 211, 407, 407, 1, 209,
  408, 408, 1, 1, 412, 412, 1, 211, 413, 413, 1, 213, 415, 415, 1, 214,
  416, 420, 2, 1, 422, 422, 1, 218, 423, 423, 1, 1, 425, 425, 1, 218,
  428, 428, 1, 1, 430, 430, 1, 218, 431, 431, 1, 1, 433, 434, 1, 217,
  435, 437, 2, 1, 439, 439, 1, 219, 440, 440, 1, 1, 444, 444, 1, 1,
  452, 452, 1, 2, 453, 453, 1, 1, 455, 455, 1, 2, 456, 456, 1, 1,
  458, 458, 1, 2, 459, 475, 2, 1, 478, 494, 2, 1, 497, 497, 1, 2,
  498, 500, 2, 1, 502, 502, 1, -97, 503, 503, 1, -56, 504, 542, 2, 1,
  544, 544, 1, -130, 546, 562, 2, 1, 570, 570, 1, 10795, 571, 571, 1, 1,
  573, 573, 1, -163, 574, 574, 1, 10792, 577, 577, 1, 1, 579, 579, 1, -195,
  580, 580, 1, 69, 581, 581, 1, 71, 582, 590, 2, 1, 880, 882, 2, 1,
  886, 886, 1, 1, 895, 895, 1, 116, 902, 902, 1, 38, 904, 906, 1, 37,
  908, 908, 1, 64, 910, 911, 1, 63, 913, 929, 1, 32, 931, 939, 1, 32,
  975, 975, 1, 8, 984, 1006, 2, 1, 1012, 1012, 1, -60, 1015, 1015, 1, 1,
  1017, 1017, 1, -7, 1018, 1018, 1, 1, 1021, 1023, 1, -130, 1024, 1039, 1, 80,
  1040, 1071, 1, 32, 1120, 1152, 2, 1, 1162, 1214, 2, 1, 1216, 1216, 1, 15,
  1217, 1229, 2, 1, 1232, 1326, 2, 1, 1329, 1366, 1, 48, 4256, 4293, 1, 7264,
  4295, 4295, 1, 7264, 4301, 4301, 1, 7264, 5024, 5103, 1, 38864, 5104, 5109, 1, 8,
  7305, 7305, 1, 1, 7312, 7354, 1, -3008, 7357, 7359, 1, -3008, 7680, 7828, 2, 1,
  7838, 7838, 1, -7615, 7840, 7934, 2, 1, 7944, 7951, 1, -8, 7960, 7965, 1, -8,
  7976, 7983, 1, -8, 7992, 7999, 1, -8, 8008, 8013, 1, -8, 8025, 8031, 2, -8,
  8040, 8047, 1, -8, 8072, 8079, 1, -8, 8088, 8095, 1, -8, 8104, 8111, 1, -8,
  8120, 8121, 1, -8, 8122, 8123, 1, -74, 8124, 8124, 1, -9, 8136, 8139, 1, -86,
  8140, 8140, 1, -9, 8152, 8153, 1, -8, 8154, 8155, 1, -100, 8168, 8169, 1, -8,
  8170, 8171, 1, -112, 8172, 8172, 1, -7, 8184, 8185, 1, -128, 8186, 8187, 1, -126,
  8188, 8188, 1, -9, 8486, 8486, 1, -7517, 8490, 8490, 1, -8383, 8491, 8491, 1, -8262,
  8498, 8498, 1, 28, 8544, 8559, 1, 16, 8579, 8579, 1, 1, 9398, 9423, 1, 26,
  11264, 11311, 1, 48, 11360, 11360, 1, 1, 11362, 11362, 1, -10743, 11363, 11363, 1, -3814,
  11364, 11364, 1, -10727, 11367, 11371, 2, 1, 11373, 11373, 1, -10780, 11374, 11374, 1, -10749,
  11375, 11375, 1, -10783, 11376, 11376, 1, -10782, 11378, 11378, 1, 1, 11381, 11381, 1, 1,
  11390, 11391, 1, -10815, 11392, 11490, 2, 1, 11499, 11501, 2, 1, 11506, 11506, 1, 1,
  42560, 42604, 2, 1, 42624, 42650, 2, 1, 42786, 42798, 2, 1, 42802, 42862, 2, 1,
  42873, 42875, 2, 1, 42877, 42877, 1, -35332, 42878, 42886, 2, 1, 42891, 42891, 1, 1,
  42893, 42893, 1, -42280, 42896, 42898, 2, 1, 42902, 42920, 2, 1, 42922, 42922, 1, -42308,
  42923, 42923, 1, -42319, 42924, 42924, 1, -42315, 42925, 42925, 1, -42305, 42926, 42926, 1, -42308,
  42928, 42928, 1, -42258, 42929, 42929, 1, -42282, 42930, 42930, 1, -42261, 42931, 42931, 1, 928,
  42932, 42946, 2, 1, 42948, 42948, 1, -48, 42949, 42949, 1, -42307, 42950, 42950, 1, -35384,
  42951, 42953, 2, 1, 42955, 42955, 1, -42343, 42956, 42956, 1, 1, 42960, 42960, 1, 1,
  42966, 42970, 2, 1, 42972, 42972, 1, -42561, 42997, 42997, 1, 1, 65313, 65338, 1, 32,
  66560, 66599, 1, 40, 66736, 66771, 1, 40, 66928, 66938, 1, 39, 66940, 66954, 1, 39,
  66956, 66962, 1, 39, 66964, 66965, 1, 39, 68736, 68786, 1, 64, 68944, 68965, 1, 32,
  71840, 71871, 1, 32, 93760, 93791, 1, 32, 125184, 125217, 1, 34,
])

/** Unicode simple lowercase mapping of one code point (KeelText.Fold): one code point to one, no locale tailoring. */
export function foldCodePoint(cp: number): number {
  if (cp < 0x80) return cp >= 65 && cp <= 90 ? cp + 32 : cp
  let lo = 0
  let hi = RUNS.length / 4 - 1
  while (lo <= hi) {
    const mid = (lo + hi) >>> 1
    const first = RUNS[mid * 4]!
    if (cp < first) hi = mid - 1
    else if (cp > RUNS[mid * 4 + 1]!) lo = mid + 1
    else return (cp - first) % RUNS[mid * 4 + 2]! === 0 ? cp + RUNS[mid * 4 + 3]! : cp
  }
  return cp
}

/**
 * Keel's case-insensitive text fold, identical to the server (KeelText.Fold, PostgreSQL `lower(x COLLATE "pg_c_utf8")`, the ClickHouse
 * fold): `İ` → `i` (not `i̇` as `toLowerCase()` gives), `ı` stays, `ẞ` → `ß` (never `ss`), `Σ` → `σ` (never final `ς`), `ǅ` → `ǆ`.
 * Lone surrogates are kept.
 */
export function foldText(value: string): string {
  // eslint-disable-next-line no-control-regex
  if (/^[\x00-\x40\x5b-\x7f]*$/.test(value)) return value
  let out = ''
  for (const ch of value) {
    const cp = ch.codePointAt(0)!
    out += cp >= 0xd800 && cp <= 0xdfff ? ch : String.fromCodePoint(foldCodePoint(cp))
  }
  return out
}

/** contains / startsWith / endsWith under {@link foldText} (KeelText.Contains & co.). */
export const foldContains = (value: string, pattern: string): boolean => foldText(value).includes(foldText(pattern))
export const foldStartsWith = (value: string, pattern: string): boolean => foldText(value).startsWith(foldText(pattern))
export const foldEndsWith = (value: string, pattern: string): boolean => foldText(value).endsWith(foldText(pattern))

/** Case-sensitive comparison in Unicode code point order (KeelText.Compare, PostgreSQL `COLLATE "C"`); UTF-16 `<` differs for
 * supplementary characters against U+E000..U+FFFF. */
export function compareCodePoints(x: string, y: string): number {
  const n = Math.min(x.length, y.length)
  for (let i = 0; i < n; i++) {
    const a = x.charCodeAt(i)
    const b = y.charCodeAt(i)
    if (a === b) continue
    if (a >= 0xd800 && b >= 0xd800) return rank(a) - rank(b)
    return a - b
  }
  return x.length - y.length
}

const rank = (c: number): number => (c >= 0xe000 ? c - 0x800 : c + 0x2000)
