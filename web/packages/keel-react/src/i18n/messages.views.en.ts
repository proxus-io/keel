import { trendEn } from './messages.trend.en'
import { alarmsEn } from './messages.alarms.en'
import { schedulesEn } from './messages.schedules.en'
import { editorsEn } from './messages.editors.en'
import { gridEn } from './messages.grid.en'
import { kanbanEn } from './messages.kanban.en'
import { controllersEn } from './messages.controllers.en'
import { appActionsEn } from './messages.appActions.en'
import { lookupEn } from './messages.lookup.en'
import { dashboardEn } from './messages.dashboard.en'
import { dashviewEn } from './messages.dashview.en'
import { aiEn } from './messages.ai.en'
import { graphEn } from './messages.graph.en'
import { seriesEn } from './messages.series.en'
import { objectSetsEn } from './messages.objectSets.en'
import { timeEn } from './messages.time.en'
import { calendarEn } from './messages.calendar.en'
import { dashbuildEn } from './messages.dashbuild.en'
import { dashexprEn } from './messages.dashexpr.en'

/** English texts of the view strategies (tabs, drawer, split) and the settings page; merged into `en`. */
export const viewsEn = {
  'tabs.strip': 'Open views',
  'tabs.close': 'Close',
  'tabs.closeTab': 'Close {name}',
  'tabs.closeOthers': 'Close others',
  'tabs.closeAll': 'Close all',
  'tabs.all': 'All open views',
  'tabs.unsaved': 'Unsaved changes',
  'tabs.shortcuts': 'Alt+W closes the active tab, Alt+PageDown / Alt+PageUp switch tabs.',
  'tabs.home': 'Start page',
  'detail.drawerClose': 'Close details',
  'detail.splitEmpty': 'Select a row to see its details.',
  'detail.splitResize': 'Resize the list and details',
  'settings.nav': 'Settings',
  'settings.title': 'Settings',
  'settings.mine': 'My preferences',
  'settings.org': 'Organization defaults',
  'settings.intro': 'Your preferences apply to you on every device. Values your organization locked cannot be changed.',
  'settings.orgIntro': 'Defaults for everyone in your organization. A locked value cannot be overridden by users.',
  'settings.localOnly': 'Settings are not stored on the server: your choices are kept on this device only.',
  'settings.viewAs': 'Viewing as another role: settings are read-only.',
  'settings.group.appearance': 'Appearance',
  'settings.group.navigation': 'Navigation',
  'settings.group.lists': 'Lists',
  'settings.group.language': 'Language',
  'settings.group.other': 'Other',
  'settings.key.ui.theme': 'Theme',
  'settings.key.ui.colorScheme': 'Color scheme',
  'settings.key.ui.viewStrategy': 'Open views',
  'settings.key.ui.detailOpenMode': 'Open details',
  'settings.key.ui.maxTabs': 'Maximum open tabs',
  'settings.key.list.pageSize': 'Rows per page',
  'settings.key.ui.locale': 'Language',
  'settings.choice.ui.viewStrategy.single': 'One at a time',
  'settings.choice.ui.viewStrategy.tabs': 'In tabs',
  'settings.choice.ui.detailOpenMode.page': 'As a page',
  'settings.choice.ui.detailOpenMode.drawer': 'In a drawer',
  'settings.choice.ui.detailOpenMode.split': 'Side by side',
  'settings.choice.ui.colorScheme.light': 'Light',
  'settings.choice.ui.colorScheme.dark': 'Dark',
  'settings.choice.ui.colorScheme.auto': 'System',
  'settings.source.force': 'Fixed by the app',
  'settings.source.user': 'Your choice',
  'settings.source.device': 'This device',
  'settings.source.tenant': 'Organization',
  'settings.source.app': 'App default',
  'settings.source.default': 'Default',
  'settings.locked': 'Locked by your organization',
  'settings.lock': 'Lock',
  'settings.lockHint': 'Users cannot override a locked value.',
  'settings.reset': 'Reset to default',
  'settings.resetAll': 'Reset all',
  'settings.clear': 'Use the app default',
  'settings.notSet': 'Not set',
  'settings.saved': 'Settings saved.',
  'settings.saveFailed': 'The settings could not be saved.',
  'settings.orgSave': 'Save organization defaults',
  'settings.orgReset': 'Reset organization defaults',
  'settings.orgResetConfirm': 'Remove every organization default and lock? Users keep their own preferences.',
  'settings.orgResetDone': 'Organization defaults removed.',
  'settings.invalid': 'Enter a value from {min} to {max}.',
  'settings.invalidToken': 'Use lowercase letters, digits and dashes.',
  ...trendEn,
  ...alarmsEn,
  ...schedulesEn,
  ...editorsEn,
  ...gridEn,
  ...kanbanEn,
  ...controllersEn,
  ...appActionsEn,
  ...lookupEn,
  ...dashboardEn,
  ...dashviewEn,
  ...aiEn,
  ...graphEn,
  ...seriesEn,
  ...objectSetsEn,
  ...timeEn,
  ...calendarEn,
  ...dashbuildEn,
  ...dashexprEn,
} as const
