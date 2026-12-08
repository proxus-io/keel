import { createContext, use, useState, type ReactNode } from 'react'

/** Chrome texts of the demo center (catalog text is English in the first cut; model captions come from the module's i18n). */
const messages = {
  en: {
    brand: 'Keel Demo Center',
    search: 'Search features…',
    filter: 'Filter',
    language: 'Language',
    auto: 'Auto (persona)',
    backendOnline: 'API online',
    backendOffline: 'API offline',
    startHere: 'Start here',
    areas: 'Areas',
    whatsNew: "What's new",
    runIt: 'Run it locally',
    ready: 'ready',
    preview: 'preview',
    planned: 'planned',
    loginAs: 'Log in as',
    liveDemo: 'Live demo',
    code: 'Code',
    fullFile: 'Full file',
    tryThis: 'Try this',
    compare: 'Compare',
    underTheHood: 'Under the hood',
    metaFor: 'GET /api/meta → this entity, as seen by',
    tests: 'Tests',
    related: 'Related',
    openFull: 'Open full screen',
    docs: 'Docs',
    notFound: 'Unknown feature.',
    noLive: 'This feature has no live part: see the code.',
    offlineHelp: 'The demo API is not reachable. Start it with:',
    loading: 'Loading…',
    features: 'features',
    reset: 'Reset progress',
  },
  tr: {
    brand: 'Keel Demo Merkezi',
    search: 'Özellik ara…',
    filter: 'Süz',
    language: 'Dil',
    auto: 'Otomatik (persona)',
    backendOnline: 'API çalışıyor',
    backendOffline: 'API kapalı',
    startHere: 'Buradan başlayın',
    areas: 'Alanlar',
    whatsNew: 'Yenilikler',
    runIt: 'Yerelde çalıştırın',
    ready: 'hazır',
    preview: 'önizleme',
    planned: 'planlandı',
    loginAs: 'Şu rolle girin',
    liveDemo: 'Canlı demo',
    code: 'Kod',
    fullFile: 'Tüm dosya',
    tryThis: 'Bunu deneyin',
    compare: 'Karşılaştır',
    underTheHood: 'Perde arkası',
    metaFor: 'GET /api/meta → bu varlık, şu kullanıcıya göre:',
    tests: 'Testler',
    related: 'İlgili',
    openFull: 'Tam ekran aç',
    docs: 'Belgeler',
    notFound: 'Bilinmeyen özellik.',
    noLive: 'Bu özelliğin canlı bölümü yok: koda bakın.',
    offlineHelp: 'Demo API’sine ulaşılamıyor. Şöyle başlatın:',
    loading: 'Yükleniyor…',
    features: 'özellik',
    reset: 'İlerlemeyi sıfırla',
  },
} as const

export type CenterKey = keyof (typeof messages)['en']
export type LocaleChoice = 'auto' | 'en' | 'tr'

interface CenterI18n {
  choice: LocaleChoice
  setChoice: (c: LocaleChoice) => void
  t: (key: CenterKey) => string
}

const Ctx = createContext<CenterI18n | null>(null)
const CHOICE_KEY = 'keel.demo.locale'
/** Read by the KeelProvider inside every demo iframe (same origin): the explicit choice wins over the persona's locale claim. */
const FRAME_KEY = 'keel.locale'

const initialChoice = (): LocaleChoice => {
  const v = localStorage.getItem(CHOICE_KEY)
  const choice: LocaleChoice = v === 'en' || v === 'tr' ? v : 'auto'
  // The shell's choice is the source of truth: a language picked inside a demo (or an older build) may have left the frames' key
  // out of step, which showed the dashboards in Turkish under an English shell.
  if (choice === 'auto') localStorage.removeItem(FRAME_KEY)
  else localStorage.setItem(FRAME_KEY, choice)
  return choice
}

export function CenterI18nProvider({ children }: { children: ReactNode }) {
  const [choice, setChoiceState] = useState<LocaleChoice>(initialChoice)
  const setChoice = (c: LocaleChoice) => {
    localStorage.setItem(CHOICE_KEY, c)
    if (c === 'auto') localStorage.removeItem(FRAME_KEY)
    else localStorage.setItem(FRAME_KEY, c)
    setChoiceState(c)
  }
  const dict = choice === 'tr' ? messages.tr : messages.en
  return <Ctx value={{ choice, setChoice, t: (key) => dict[key] }}>{children}</Ctx>
}

export const useCenterI18n = (): CenterI18n => {
  const value = use(Ctx)
  if (!value) throw new Error('CenterI18nProvider missing')
  return value
}
