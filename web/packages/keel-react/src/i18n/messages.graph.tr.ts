import type { graphEn } from './messages.graph.en'

/** Turkish texts of the Relations panel and the graph explorer (every key of `graphEn`). */
export const graphTr = {
  'graph.title': '{label} ilişkileri',
  'graph.panelEmpty': 'Görebileceğiniz ilişkili nesne yok.',
  'graph.more': '+{count} tane daha gösterilmiyor',
  'graph.open': 'İlişki gezginini aç',
  'graph.expand': 'Genişlet',
  'graph.expanded': 'Genişletildi',
  'graph.openObject': 'Aç',
  'graph.relations': 'İlişkiler',
  'graph.allRelations': 'Tüm ilişkiler',
  'graph.direction': 'Yön',
  'graph.both': 'Her iki yön',
  'graph.out': 'Giden',
  'graph.in': 'Gelen',
  'graph.depth': 'Derinlik',
  'graph.reset': 'Sıfırla',
  'graph.legend': 'Gösterge',
  'graph.list': 'Gezgindeki nesneler',
  'graph.limitReached': 'Grafik boyut sınırına ulaştı; bazı nesneler gösterilmiyor. İlişkileri veya derinliği daraltın.',
  'graph.truncated': '{count} ilişkili nesne daha yüklenmedi.',
  'graph.hidden': 'Gizli',
  'graph.nodeCount': '{nodes} nesne, {edges} bağlantı',
} as const satisfies Record<keyof typeof graphEn, string>
