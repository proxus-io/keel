/**
 * Fluent 2 styling of the alarm notification center and console: dropdown entries are subtle list items (NeutralBackground1Hover on hover,
 * brand accent for unread ones), severity badges use the Fluent status palettes, critical active rows get a danger accent. Scoped like
 * controlsCss.
 */
export const alarmsCss = /* css */ `
:scope .keel-alarm-item {
  border-radius: var(--fluent-borderRadiusMedium);
  transition: background-color var(--fluent-durationFaster) var(--fluent-curveEasyEase);
}
:scope .keel-alarm-item:hover { background: var(--fluent-colorNeutralBackground1Hover); }
:scope .keel-alarm-item:active { background: var(--fluent-colorNeutralBackground1Pressed); }
:scope .keel-alarm-item:focus-visible { outline: var(--fluent-strokeWidthThick) solid var(--fluent-colorStrokeFocus2); outline-offset: 0; }
:scope .keel-alarm-item[data-unread='true'] { border-inline-start-color: var(--fluent-colorCompoundBrandStroke); }
:scope .keel-alarm-severity[data-severity='critical'] { background: var(--fluent-colorStatusDangerForeground1); color: var(--fluent-colorNeutralForegroundOnBrand); }
:scope .keel-alarm-severity[data-severity='warning'] { background: var(--fluent-colorStatusWarningBackground1); color: var(--fluent-colorStatusWarningForeground1); border: 1px solid var(--fluent-colorStatusWarningBorder1); }
:scope .keel-alarm-severity[data-severity='info'] { background: var(--fluent-colorBrandBackground2); color: var(--fluent-colorBrandForeground2); }
:scope .keel-alarm-row[data-severity='critical'][data-state='active'] > td:first-child { box-shadow: inset var(--fluent-strokeWidthThicker) 0 0 var(--fluent-colorStatusDangerForeground1); }

@media (prefers-reduced-motion: reduce) {
  :scope .keel-alarm-item { transition: none; }
}
`
