// The tree-shaken ECharts build of dashboards (gauge, bar, pie, custom state timelines; canvas renderer). Imported only through
// loadECharts (a dynamic import): the main bundle never contains ECharts.

import { BarChart, CustomChart, GaugeChart, PieChart } from 'echarts/charts'
import { AriaComponent, GraphicComponent, GridComponent, LegendComponent, MarkLineComponent, TooltipComponent } from 'echarts/components'
import { init, use } from 'echarts/core'
import { CanvasRenderer } from 'echarts/renderers'
// zrender's canvas painter self-registers here; production bundlers drop CanvasRenderer's registration otherwise (zrender's
// sideEffects list keeps only this file), and init then fails with "painter is not a constructor".
import 'zrender/lib/canvas/canvas.js'

use([GaugeChart, BarChart, PieChart, CustomChart, GraphicComponent, GridComponent, TooltipComponent, LegendComponent, AriaComponent, MarkLineComponent, CanvasRenderer])

export { init }
