import {
  BooleanEditor,
  DateEditor,
  DateTimeEditor,
  EnumEditor,
  GuidEditor,
  JsonEditor,
  NumberEditor,
  SpinNumberEditor,
  StringEditor,
} from '../editors/basic'
import { RadioChoiceEditor, SegmentedChoiceEditor } from '../editors/choice'
import { ColorEditor, PasswordEditor, RatingEditor } from '../editors/extra'
import { FileEditor } from '../editors/FileEditor'
import { ImageEditor } from '../editors/ImageEditor'
import { LookupEditor } from '../editors/LookupEditor'
import { TimeZoneEditor, WorkCalendarEditor } from '../editors/BusinessEditors'
import { AttachmentsPanel } from '../views/attachments/AttachmentsPanel'
import { HistoryPanel } from '../views/detail/HistoryPanel'
import { UserEditor } from '../users/UserEditor'
import { TrendPanel } from '../views/trend/TrendPanel'
import { AlarmsPanel } from '../alarms/AlarmsPanel'
import { RelationsPanel } from '../views/graph/RelationsPanel'
import { SeriesPanel } from '../views/series/SeriesPanel'
import { KeelRegistry } from './registry'
import { BooleanCell, EnumBadgeCell, ProgressCell, ReferenceCell, UserCell } from '../views/list/cells'

/**
 * A registry with the built-in editor for every data type, the reference lookup editor, the file / image / user editors, the optional
 * editor aliases (`radio` / `segmented` for enums and booleans, `spin` for numbers, `rating`, `color`, `password`, `timeZone`, `workCalendar`), the built-in list
 * cells (boolean, enum badge, reference link, `progress` / `percent` bar, `user` name), the History panel, the Trends panel, the Alarms panel, the Relations panel and the Series panel.
 */
export const createDefaultRegistry = (): KeelRegistry =>
  new KeelRegistry()
    .registerEditor('string', StringEditor)
    .registerEditor('int32', NumberEditor)
    .registerEditor('int64', NumberEditor)
    .registerEditor('decimal', NumberEditor)
    .registerEditor('double', NumberEditor)
    .registerEditor('boolean', BooleanEditor)
    .registerEditor('guid', GuidEditor)
    .registerEditor('enum', EnumEditor)
    .registerEditor('date', DateEditor)
    .registerEditor('dateTime', DateTimeEditor)
    .registerEditor('json', JsonEditor)
    .registerEditor('reference', LookupEditor)
    .registerEditor({ alias: 'file' }, FileEditor)
    .registerEditor({ alias: 'image' }, ImageEditor)
    .registerEditor({ alias: 'user' }, UserEditor)
    .registerEditor({ alias: 'radio' }, RadioChoiceEditor)
    .registerEditor({ alias: 'segmented' }, SegmentedChoiceEditor)
    .registerEditor({ alias: 'spin' }, SpinNumberEditor)
    .registerEditor({ alias: 'rating' }, RatingEditor)
    .registerEditor({ alias: 'color' }, ColorEditor)
    .registerEditor({ alias: 'password' }, PasswordEditor)
    .registerEditor({ alias: 'timeZone' }, TimeZoneEditor)
    .registerEditor({ alias: 'workCalendar' }, WorkCalendarEditor)
    .registerCell('boolean', BooleanCell)
    .registerCell('enum', EnumBadgeCell)
    .registerCell('reference', ReferenceCell)
    .registerCell({ alias: 'progress' }, ProgressCell)
    .registerCell({ alias: 'percent' }, ProgressCell)
    .registerCell({ alias: 'user' }, UserCell)
    .registerPanel('history', HistoryPanel)
    .registerPanel('attachments', AttachmentsPanel)
    .registerPanel('trends', TrendPanel)
    .registerPanel('alarms', AlarmsPanel)
    .registerPanel('relations', RelationsPanel)
    .registerPanel('series', SeriesPanel)
