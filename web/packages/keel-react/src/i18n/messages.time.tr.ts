import type { timeEn } from './messages.time.en'

/** Turkish texts of time zones, formatting locales and week start (every key of `timeEn`). */
export const timeTr = {
  'zone.hint': 'Profilinizde {zone} seçili; bu cihaz {device} diliminde.',
  'zone.useDevice': '{device} kullan',
  'zone.keep': '{zone} kalsın',
  'zone.inZone': 'Saatler {zone} diliminde',
  'zone.gap': 'Bu saat {zone} diliminde yok (saatler ileri alınıyor); {time} olarak kaydedilir.',
  'zone.overlap': 'Bu saat {zone} diliminde iki kez yaşanıyor (saatler geri alınıyor); ilki kaydedilir.',
  'settings.group.regional': 'Bölge ve saat',
  'settings.key.time.zone': 'Saat dilimi',
  'settings.key.ui.formatLocale': 'Biçimler',
  'settings.key.ui.weekStart': 'Haftanın ilk günü',
  'settings.choice.ui.weekStart.auto': 'Biçimlere göre',
  'settings.choice.ui.weekStart.mon': 'Pazartesi',
  'settings.choice.ui.weekStart.sun': 'Pazar',
  'settings.choice.ui.weekStart.sat': 'Cumartesi',
  'settings.key.money.currency': 'Varsayılan para birimi',
  'settings.key.ui.unitSystem': 'Birimler',
  'settings.choice.ui.unitSystem.metric': 'Metrik (kaydedildiği gibi)',
  'settings.choice.ui.unitSystem.imperial': 'İngiliz/ABD (°F, psi, lb, ft, gal)',
  'settings.zonePlaceholder': 'Saat dilimi ara…',
  'settings.localePlaceholder': 'Biçim seçin…',
  'settings.formatPreview': 'Önizleme: {date} · {time} · {number}',
  'settings.formatOther': 'Diğer (BCP 47 etiketi)',
} as const satisfies Record<keyof typeof timeEn, string>
