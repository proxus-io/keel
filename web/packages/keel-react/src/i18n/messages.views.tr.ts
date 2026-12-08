import { trendTr } from './messages.trend.tr'
import { alarmsTr } from './messages.alarms.tr'
import { schedulesTr } from './messages.schedules.tr'
import { editorsTr } from './messages.editors.tr'
import { gridTr } from './messages.grid.tr'
import { kanbanTr } from './messages.kanban.tr'
import { controllersTr } from './messages.controllers.tr'
import { appActionsTr } from './messages.appActions.tr'
import { lookupTr } from './messages.lookup.tr'
import { dashboardTr } from './messages.dashboard.tr'
import { dashviewTr } from './messages.dashview.tr'
import { aiTr } from './messages.ai.tr'
import { graphTr } from './messages.graph.tr'
import { seriesTr } from './messages.series.tr'
import { objectSetsTr } from './messages.objectSets.tr'
import { timeTr } from './messages.time.tr'
import { calendarTr } from './messages.calendar.tr'
import { dashbuildTr } from './messages.dashbuild.tr'
import { dashexprTr } from './messages.dashexpr.tr'
import type { viewsEn } from './messages.views.en'

/** Turkish texts of the view strategies and the settings page (every key of `viewsEn`). */
export const viewsTr = {
  'tabs.strip': 'Açık görünümler',
  'tabs.close': 'Kapat',
  'tabs.closeTab': '{name} sekmesini kapat',
  'tabs.closeOthers': 'Diğerlerini kapat',
  'tabs.closeAll': 'Tümünü kapat',
  'tabs.all': 'Tüm açık görünümler',
  'tabs.unsaved': 'Kaydedilmemiş değişiklikler',
  'tabs.shortcuts': 'Alt+W etkin sekmeyi kapatır, Alt+PageDown / Alt+PageUp sekmeler arasında geçer.',
  'tabs.home': 'Başlangıç sayfası',
  'detail.drawerClose': 'Ayrıntıları kapat',
  'detail.splitEmpty': 'Ayrıntılarını görmek için bir satır seçin.',
  'detail.splitResize': 'Liste ve ayrıntı genişliğini ayarla',
  'settings.nav': 'Ayarlar',
  'settings.title': 'Ayarlar',
  'settings.mine': 'Tercihlerim',
  'settings.org': 'Kuruluş varsayılanları',
  'settings.intro': 'Tercihleriniz her cihazda sizin için geçerlidir. Kuruluşunuzun kilitlediği değerler değiştirilemez.',
  'settings.orgIntro': 'Kuruluşunuzdaki herkes için varsayılanlar. Kilitli bir değeri kullanıcılar değiştiremez.',
  'settings.localOnly': 'Ayarlar sunucuda saklanmıyor: seçimleriniz yalnızca bu cihazda tutulur.',
  'settings.viewAs': 'Başka bir rol olarak görüntülüyorsunuz: ayarlar salt okunurdur.',
  'settings.group.appearance': 'Görünüm',
  'settings.group.navigation': 'Gezinme',
  'settings.group.lists': 'Listeler',
  'settings.group.language': 'Dil',
  'settings.group.other': 'Diğer',
  'settings.key.ui.theme': 'Tema',
  'settings.key.ui.colorScheme': 'Renk düzeni',
  'settings.key.ui.viewStrategy': 'Görünümleri aç',
  'settings.key.ui.detailOpenMode': 'Ayrıntıları aç',
  'settings.key.ui.maxTabs': 'En fazla açık sekme',
  'settings.key.list.pageSize': 'Sayfa başına satır',
  'settings.key.ui.locale': 'Dil',
  'settings.choice.ui.viewStrategy.single': 'Tek tek',
  'settings.choice.ui.viewStrategy.tabs': 'Sekmelerde',
  'settings.choice.ui.detailOpenMode.page': 'Sayfa olarak',
  'settings.choice.ui.detailOpenMode.drawer': 'Yan panelde',
  'settings.choice.ui.detailOpenMode.split': 'Yan yana',
  'settings.choice.ui.colorScheme.light': 'Açık',
  'settings.choice.ui.colorScheme.dark': 'Koyu',
  'settings.choice.ui.colorScheme.auto': 'Sistem',
  'settings.source.force': 'Uygulama tarafından sabit',
  'settings.source.user': 'Sizin seçiminiz',
  'settings.source.device': 'Bu cihaz',
  'settings.source.tenant': 'Kuruluş',
  'settings.source.app': 'Uygulama varsayılanı',
  'settings.source.default': 'Varsayılan',
  'settings.locked': 'Kuruluşunuz tarafından kilitlendi',
  'settings.lock': 'Kilitle',
  'settings.lockHint': 'Kullanıcılar kilitli bir değeri değiştiremez.',
  'settings.reset': 'Varsayılana dön',
  'settings.resetAll': 'Tümünü sıfırla',
  'settings.clear': 'Uygulama varsayılanını kullan',
  'settings.notSet': 'Ayarlanmadı',
  'settings.saved': 'Ayarlar kaydedildi.',
  'settings.saveFailed': 'Ayarlar kaydedilemedi.',
  'settings.orgSave': 'Kuruluş varsayılanlarını kaydet',
  'settings.orgReset': 'Kuruluş varsayılanlarını sıfırla',
  'settings.orgResetConfirm': 'Tüm kuruluş varsayılanları ve kilitler kaldırılsın mı? Kullanıcıların kendi tercihleri korunur.',
  'settings.orgResetDone': 'Kuruluş varsayılanları kaldırıldı.',
  'settings.invalid': '{min} ile {max} arasında bir değer girin.',
  'settings.invalidToken': 'Küçük harf, rakam ve tire kullanın.',
  ...trendTr,
  ...alarmsTr,
  ...schedulesTr,
  ...editorsTr,
  ...gridTr,
  ...kanbanTr,
  ...controllersTr,
  ...appActionsTr,
  ...lookupTr,
  ...dashboardTr,
  ...dashviewTr,
  ...aiTr,
  ...graphTr,
  ...seriesTr,
  ...objectSetsTr,
  ...timeTr,
  ...calendarTr,
  ...dashbuildTr,
  ...dashexprTr,
} as const satisfies Record<keyof typeof viewsEn, string>
