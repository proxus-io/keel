// The tree-shaken ECharts build of dashboards (gauge, bar, pie, custom state timelines; canvas renderer). Imported only through
// loadECharts (a dynamic import): the main bundle never contains ECharts.

import { BarChart, CustomChart, GaugeChart, PieChart } from 'echarts/charts'
import { AriaComponent, GraphicComponent, GridComponent, LegendComponent, MarkLineComponent, TooltipComponent } from 'echarts/components'
import { init, use } from 'echarts/core'
import { CanvasRenderer } from 'echarts/renderers'

use([GaugeChart, BarChart, PieChart, CustomChart, GraphicComponent, GridComponent, TooltipComponent, LegendComponent, AriaComponent, MarkLineComponent, CanvasRenderer])

export { init }
