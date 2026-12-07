import type { aiEn } from './messages.ai.en'

/** Turkish texts of natural-language filters (every key of `aiEn`). */
export const aiTr = {
  'ai.placeholder': 'Sorun: ör. 1000 üzeri ödenmiş siparişler…',
  'ai.label': '{entity} için filtreyi tarif edin',
  'ai.paletteCommand': 'Doğal dille filtrele…',
  'ai.suggested': 'Önerilen filtre',
  'ai.review': 'Koşulları gözden geçirip Uygula’ya basın. Siz uygulayana kadar hiçbir şey filtrelenmez.',
  'ai.me': 'ben',
  'ai.dropped': 'Önerinin {count} bölümü oluşturucuda gösterilemediği için dışarıda bırakıldı.',
  'ai.nothingUsable': 'Öneride bu listenin gösterebileceği bir koşul yok. Açıklamayı yeniden ifade edin.',
} as const satisfies Record<keyof typeof aiEn, string>
