import { registerMessages } from '@keel/react'

/** UI texts of the demo controllers (ctx.t); English and Turkish. */
registerMessages('en', {
  'demo.copyLink': 'Copy link',
  'demo.linkCopied': 'Link copied',
  'demo.linkCopyFailed': 'Copy this link: {url}',
  'demo.dueOnRequired': 'Due on (required for {priority})',
  'demo.dueOnDefaulted': 'Due date set to {date} for a {priority} ticket.',
  'demo.closeMixed': 'The selection mixes closed and open tickets: select only open ones.',
  'demo.estimateTitle': 'Large estimate',
  'demo.estimateConfirm': 'The estimate is {hours} hours (over {limit}). Save anyway?',
  'demo.estimateKeep': 'Save anyway',
  'demo.estimateCancelled': 'Reduce the estimate or split the ticket.',
})
registerMessages('tr', {
  'demo.copyLink': 'Bağlantıyı kopyala',
  'demo.linkCopied': 'Bağlantı kopyalandı',
  'demo.linkCopyFailed': 'Bu bağlantıyı kopyalayın: {url}',
  'demo.dueOnRequired': 'Bitiş tarihi ({priority} için zorunlu)',
  'demo.dueOnDefaulted': '{priority} bilet için bitiş tarihi {date} olarak ayarlandı.',
  'demo.closeMixed': 'Seçimde kapalı ve açık biletler karışık: yalnızca açık olanları seçin.',
  'demo.estimateTitle': 'Büyük tahmin',
  'demo.estimateConfirm': 'Tahmin {hours} saat ({limit} saatin üzerinde). Yine de kaydedilsin mi?',
  'demo.estimateKeep': 'Yine de kaydet',
  'demo.estimateCancelled': 'Tahmini düşürün ya da bileti bölün.',
})
