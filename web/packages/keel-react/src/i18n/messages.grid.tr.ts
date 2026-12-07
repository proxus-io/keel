import type { gridEn } from './messages.grid.en'

/** Turkish texts of the grid column tools; merged into `tr`. */
export const gridTr = {
  'grid.columnMenu': 'Sütun seçenekleri: {caption}',
  'grid.resize': '{caption} genişliği (ok tuşları; çift tıklama veya Enter sıfırlar)',
  'grid.pinLeft': 'Sola sabitle',
  'grid.pinRight': 'Sağa sabitle',
  'grid.unpin': 'Sabitlemeyi kaldır',
  'grid.moveLeft': 'Sola taşı',
  'grid.moveRight': 'Sağa taşı',
  'grid.moveUp': '{caption} yukarı taşı',
  'grid.moveDown': '{caption} aşağı taşı',
  'grid.resetWidth': 'Genişliği sıfırla',
  'grid.resetLayout': 'Sütunları sıfırla',
  'grid.total': 'Toplam',
  'grid.totalNone': 'Toplam yok',
  'grid.fn.count': 'Adet',
  'grid.fn.sum': 'Toplam',
  'grid.fn.avg': 'Ortalama',
  'grid.fn.min': 'En küçük',
  'grid.fn.max': 'En büyük',
  'grid.totalsRow': 'Filtrelenmiş tüm satırların toplamları',
  'grid.totalsError': 'Toplamlar alınamadı',
  'grid.cellTrue': 'Evet',
  'grid.cellFalse': 'Hayır',
  'grid.openReference': '{caption} aç',
} as const satisfies Record<keyof typeof gridEn, string>
