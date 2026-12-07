import { registerMessages } from '@keel/react'

/** The sample app's own UI texts (framework texts and model captions come from @keel/react and /api/meta). */
registerMessages('en', {
  'sample.account': 'Account',
  'sample.roles': 'Roles',
  'sample.signOut': 'Sign out',
  'sample.welcome': 'Welcome, {name}',
  'sample.signedInRoles': 'Signed in with roles: {roles}',
  'sample.noRoles': '(none)',
  'sample.kindTelemetry': 'Telemetry (ClickHouse)',
  'sample.kindEntity': 'Entity (PostgreSQL)',
  'sample.copyLink': 'Copy link',
  'sample.linkCopied': 'Link copied',
  'sample.skuHint': 'Use letters, digits and single dashes, e.g. SKU-1111-0001',
  'sample.skuDescription': 'Stock keeping unit',
  'sample.pricingRatios': 'Pricing ratios',
  'sample.marginPct': 'Margin %',
  'sample.markupPct': 'Markup %',
  'sample.pricingNote': 'Computed from Price and Cost as you edit; not stored.',
})

registerMessages('tr', {
  'sample.account': 'Hesap',
  'sample.roles': 'Roller',
  'sample.signOut': 'Oturumu kapat',
  'sample.welcome': 'Hoş geldiniz, {name}',
  'sample.signedInRoles': 'Oturum rolleri: {roles}',
  'sample.noRoles': '(yok)',
  'sample.kindTelemetry': 'Telemetri (ClickHouse)',
  'sample.kindEntity': 'Varlık (PostgreSQL)',
  'sample.copyLink': 'Bağlantıyı kopyala',
  'sample.linkCopied': 'Bağlantı kopyalandı',
  'sample.skuHint': 'Harf, rakam ve tek tire kullanın, ör. SKU-1111-0001',
  'sample.skuDescription': 'Stok kodu',
  'sample.pricingRatios': 'Fiyat oranları',
  'sample.marginPct': 'Kâr marjı %',
  'sample.markupPct': 'Maliyet üzeri kâr %',
  'sample.pricingNote': 'Fiyat ve Maliyet’ten siz düzenledikçe hesaplanır; saklanmaz.',
})
