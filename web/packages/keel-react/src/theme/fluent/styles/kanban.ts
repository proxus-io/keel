/**
 * Fluent 2 styling of Kanban boards: columns are subtle NeutralBackground2 lanes with a Stroke2 outline; cards follow the Fluent Card
 * (NeutralBackground1, 4 px radius, shadow4, shadow8 on hover, brand focus ring); drop targets use the brand stroke and the brand
 * background, refused targets fade; a column over its WIP limit gets a danger accent. Scoped like controlsCss.
 */
export const kanbanCss = /* css */ `
:scope .keel-kanban-column {
  background: var(--fluent-colorNeutralBackground2);
  border: 1px solid var(--fluent-colorNeutralStroke2);
  border-radius: var(--fluent-borderRadiusLarge);
  transition: background-color var(--fluent-durationFaster) var(--fluent-curveEasyEase), border-color var(--fluent-durationFaster) var(--fluent-curveEasyEase);
}
:scope .keel-kanban-column-header { padding: 10px 12px; border-bottom: 1px solid var(--fluent-colorNeutralStroke2); }
:scope .keel-kanban-column-title { font-size: 14px; line-height: 20px; font-weight: 600; color: var(--fluent-colorNeutralForeground1); }
:scope .keel-kanban-column[data-wip='over'] .keel-kanban-column-header { box-shadow: inset 0 var(--fluent-strokeWidthThicker) 0 var(--fluent-colorStatusDangerForeground1); }
:scope .keel-kanban-column[data-wip='over'] .keel-kanban-count { background: var(--fluent-colorStatusDangerBackground1); color: var(--fluent-colorStatusDangerForeground1); border: 1px solid var(--fluent-colorStatusDangerBorder1); }
:scope .keel-kanban-column[data-drop='allowed'] { border-color: var(--fluent-colorBrandStroke2); border-style: dashed; }
:scope .keel-kanban-column[data-drop='over'] { border-color: var(--fluent-colorCompoundBrandStroke); background: var(--fluent-colorBrandBackground2); }
:scope .keel-kanban-column[data-drop='refused'] { opacity: 0.5; }

/* Cards: Fluent Card anatomy. */
:scope .keel-kanban-card {
  background: var(--fluent-colorNeutralBackground1);
  border: 1px solid transparent;
  border-radius: var(--fluent-borderRadiusMedium);
  box-shadow: var(--fluent-shadow4);
  padding: 12px;
  transition: box-shadow var(--fluent-durationFaster) var(--fluent-curveEasyEase);
}
:scope .keel-kanban-card:hover { border-color: transparent; box-shadow: var(--fluent-shadow8); background: var(--fluent-colorNeutralBackground1Hover); }
:scope .keel-kanban-card:active { background: var(--fluent-colorNeutralBackground1Pressed); }
:scope .keel-kanban-card:focus-visible { outline: var(--fluent-strokeWidthThick) solid var(--fluent-colorStrokeFocus2); outline-offset: 0; }
:scope .keel-kanban-card-title { font-size: 14px; line-height: 20px; color: var(--fluent-colorNeutralForeground1); }
:scope .keel-kanban-card-link:hover { color: var(--fluent-colorBrandForegroundLinkHover); }
:scope .keel-kanban-card-field { font-size: 12px; line-height: 16px; }

@media (prefers-reduced-motion: reduce) {
  :scope .keel-kanban-column, :scope .keel-kanban-card { transition: none; }
}
`
