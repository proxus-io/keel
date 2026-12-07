// Built-in widgets of runtime dashboards, registered on import (registerBuiltinWidgets is idempotent; hosts may replace a kind
// with registerWidget afterwards).

import {
  IconAlarm, IconChartBar, IconChartDonut, IconChartLine, IconClock, IconGauge, IconLayoutRows, IconLink, IconList, IconMarkdown,
  IconNumber, IconPhoto, IconBulb, IconTable, IconTimeline, IconAdjustmentsHorizontal,
} from '@tabler/icons-react'
import type { DashboardWidget, WidgetType } from '../model/doc'
import { getWidget, registerWidget, type WidgetDefinition } from '../registry'
import { BarBody } from './BarWidget'
import { BarGaugeBody } from './BarGaugeWidget'
import { ClockWidgetView } from './ClockWidget'
import { ImageWidgetView, LinksWidgetView, MarkdownWidgetView } from './ContentWidgets'
import { GaugeBody } from './GaugeWidget'
import { AlarmsWidgetView, ListWidgetView } from './ObjectWidgets'
import { PieBody } from './PieWidget'
import { StateBody } from './StateWidget'
import { StatBody } from './StatWidget'
import { StateTimelineBody } from './StateTimelineWidget'
import { TableBody } from './TableWidget'
import { TimeseriesBody } from './TimeseriesWidget'
import { GaugeOptionsEditor, MarkdownOptionsEditor, StatOptionsEditor, TimeseriesOptionsEditor } from './OptionsEditors'
import { WIDGET_DEFAULTS } from './widgetOptions'
import { withDataStates } from './WidgetState'

const template = (type: WidgetType, extra: Partial<DashboardWidget> = {}): (() => DashboardWidget) => () => ({
  type,
  title: '',
  options: structuredClone(WIDGET_DEFAULTS[type]) as unknown as Record<string, unknown>,
  ...extra,
})

const BUILTIN: WidgetDefinition[] = [
  { type: 'timeseries', label: 'dashview.widget.timeseries', icon: IconChartLine, defaultSize: { w: 12, h: 9 }, sources: ['telemetry', 'objectSeries', 'entity'],
    create: template('timeseries', { queries: [{ ref: 'A', source: 'telemetry', entity: '', series: [{ field: '', fn: 'avg' }] }] }), Component: withDataStates(TimeseriesBody, 'chart'), OptionsEditor: TimeseriesOptionsEditor },
  { type: 'stat', label: 'dashview.widget.stat', icon: IconNumber, defaultSize: { w: 4, h: 5 }, sources: ['entity', 'telemetry', 'latest', 'objectSeries'],
    create: template('stat'), Component: withDataStates(StatBody, 'value'), OptionsEditor: StatOptionsEditor },
  { type: 'gauge', label: 'dashview.widget.gauge', icon: IconGauge, defaultSize: { w: 5, h: 7 }, sources: ['latest', 'entity', 'telemetry', 'objectSeries'],
    create: template('gauge', { fieldConfig: { defaults: { min: 0, max: 100, thresholds: [{ value: null, color: 'green' }, { value: 80, color: 'red' }] } } }),
    Component: withDataStates(GaugeBody, 'value'), OptionsEditor: GaugeOptionsEditor },
  { type: 'bargauge', label: 'dashview.widget.bargauge', icon: IconAdjustmentsHorizontal, defaultSize: { w: 8, h: 7 }, sources: ['latest', 'entity', 'telemetry'],
    create: template('bargauge'), Component: withDataStates(BarGaugeBody, 'bars') },
  { type: 'state', label: 'dashview.widget.state', icon: IconBulb, defaultSize: { w: 8, h: 5 }, sources: ['latest', 'entity', 'telemetry'],
    create: template('state'), Component: withDataStates(StateBody, 'value') },
  { type: 'statetimeline', label: 'dashview.widget.statetimeline', icon: IconTimeline, defaultSize: { w: 12, h: 7 }, sources: ['telemetry', 'objectSeries'],
    create: template('statetimeline'), Component: withDataStates(StateTimelineBody, 'chart') },
  { type: 'bar', label: 'dashview.widget.bar', icon: IconChartBar, defaultSize: { w: 8, h: 8 }, sources: ['entity', 'telemetry'],
    create: template('bar', { crossFilter: true }), Component: withDataStates(BarBody, 'bars') },
  { type: 'pie', label: 'dashview.widget.pie', icon: IconChartDonut, defaultSize: { w: 6, h: 8 }, sources: ['entity'],
    create: template('pie', { crossFilter: true }), Component: withDataStates(PieBody, 'chart') },
  { type: 'table', label: 'dashview.widget.table', icon: IconTable, defaultSize: { w: 12, h: 8 }, sources: ['entity', 'latest', 'telemetry'],
    create: template('table'), Component: withDataStates(TableBody, 'table') },
  { type: 'list', label: 'dashview.widget.list', icon: IconList, defaultSize: { w: 12, h: 8 }, sources: ['entity'], create: template('list'), Component: ListWidgetView },
  { type: 'alarms', label: 'dashview.widget.alarms', icon: IconAlarm, defaultSize: { w: 12, h: 8 }, sources: ['alarms'],
    create: template('alarms', { queries: [{ ref: 'A', source: 'alarms', state: 'active' }] }), Component: AlarmsWidgetView },
  { type: 'markdown', label: 'dashview.widget.markdown', icon: IconMarkdown, defaultSize: { w: 8, h: 4 }, sources: ['none'], create: template('markdown'), Component: MarkdownWidgetView, OptionsEditor: MarkdownOptionsEditor },
  { type: 'image', label: 'dashview.widget.image', icon: IconPhoto, defaultSize: { w: 6, h: 6 }, sources: ['none'], create: template('image'), Component: ImageWidgetView },
  { type: 'links', label: 'dashview.widget.links', icon: IconLink, defaultSize: { w: 6, h: 3 }, sources: ['none'], create: template('links', { links: [] }), Component: LinksWidgetView },
  { type: 'clock', label: 'dashview.widget.clock', icon: IconClock, defaultSize: { w: 4, h: 4 }, sources: ['none'], create: template('clock'), Component: ClockWidgetView },
]

/** Widgets in picker order (the builder lists these). */
export const builtinWidgetTypes: readonly string[] = BUILTIN.map((w) => w.type)

/** Registers the built-in widgets that are not registered yet (a host's own replacement registered earlier wins). */
export const registerBuiltinWidgets = (): void => {
  for (const w of BUILTIN) if (!getWidget(w.type)) registerWidget(w)
}

registerBuiltinWidgets()

/** A placeholder icon for unknown widget kinds. */
export const UnknownWidgetIcon = IconLayoutRows
