import type { editorsEn } from './messages.editors.en'

/** Turkish texts of the property editors, list grid / toolbar literals and history (every key of `editorsEn`). */
export const editorsTr = {
  'editor.clear': '{caption} alanını temizle',
  'editor.passwordToggle': '{caption} göster veya gizle',
  'editor.eyeDropper': 'Ekrandan renk seç',
  'list.clearFilter': '1 filtreyi temizle',
  'list.clearFilters': '{count} filtreyi temizle',
  'list.rowsError': 'Kayıtlar yüklenemedi: {message}',
  'list.moreRowsError': 'Daha fazla kayıt yüklenemedi: {message}',
  'history.by': '{user} tarafından',
  'history.reason': 'Gerekçe: {reason}',
  'history.valueHidden': 'değer gizli',
} as const satisfies Record<keyof typeof editorsEn, string>
