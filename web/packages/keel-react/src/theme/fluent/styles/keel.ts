/**
 * Fluent 2 styling of Keel's own markup (keel.css): the data grid (Fluent DataGrid header, 44 px-class rows with Stroke2 dividers,
 * subtle hover and selection), the view tab strip (underline indicator), navigation captions, the split divider, the root scheme
 * variables keel.css pins with a high specificity, and reduced motion. Scoped like controlsCss.
 */
export const keelCss = /* css */ `
/* keel.css pins the dimmed color on :root:root[data-mantine-color-scheme]; the preset's token wins over it. */
:scope:scope:scope[data-mantine-color-scheme] { --mantine-color-dimmed: var(--fluent-colorNeutralForeground3); }

/* Data grid: Body1 cells, Body1Strong header, Stroke2 row dividers, subtle hover, neutral selection. */
:scope .keel-grid-scroll { border-color: var(--keel-grid-border); background: var(--fluent-colorNeutralBackground1); }
:scope .keel-grid thead th {
  font-weight: 600;
  line-height: 20px;
  padding: 9px 8px;
  color: var(--fluent-colorNeutralForeground1);
  border-bottom: 1px solid var(--fluent-colorNeutralStroke2);
}
:scope .keel-grid thead th:hover { background: var(--fluent-colorSubtleBackgroundHover); }
:scope .keel-grid td { padding: 0 8px; color: var(--fluent-colorNeutralForeground1); border-bottom: 1px solid var(--fluent-colorNeutralStroke2); }
:scope .keel-grid tbody tr:hover > td { background: var(--fluent-colorSubtleBackgroundHover); }
:scope .keel-grid tbody tr[data-selected] > td,
:scope .keel-grid tbody tr[data-selected]:hover > td { background: var(--keel-grid-row-selected); }
:scope .keel-grid tbody tr:active > td { background: var(--fluent-colorSubtleBackgroundPressed); }
:scope .keel-grid .keel-select-cell { padding-inline-start: 12px; }
:scope .keel-sort-index { font-size: 10px; }
:scope .keel-group-row td { background: var(--keel-grid-group-bg); font-weight: 600; }
:scope .keel-grid-loading { font-size: 12px; color: var(--fluent-colorNeutralForeground3); }
:scope .keel-row-link:focus-visible { outline-offset: -2px; }

/* Column tools: Fluent DataGrid resize divider (brand stroke), frozen columns on NeutralBackground1 with a Shadow4-like edge,
   the totals row as a Body1Strong footer above a Stroke1 divider (colors: the --keel-grid-* variables of vars.ts). */
:scope .keel-resize-handle { width: 4px; border-radius: var(--fluent-borderRadiusSmall); }
:scope .keel-grid thead th[data-drop-target] { box-shadow: inset 2px 0 0 var(--fluent-colorBrandStroke1); }
:scope .keel-grid tbody tr:hover > td.keel-pinned { background-image: none; }
:scope .keel-grid tfoot td {
  height: 36px;
  padding: 0 8px;
  color: var(--fluent-colorNeutralForeground1);
  border-top: 1px solid var(--fluent-colorNeutralStroke1);
  border-bottom: 0;
}
:scope .keel-total-fn { color: var(--fluent-colorNeutralForeground3); opacity: 1; }
:scope .keel-cell-link { color: var(--fluent-colorBrandForegroundLink); }
:scope .keel-cell-link:hover { color: var(--fluent-colorBrandForegroundLinkHover); }

/* View tab strip (tabbed shell): Fluent TabList anatomy with the 3 px brand indicator under the active tab. */
:scope .keel-tabs { background: var(--fluent-colorNeutralBackground1); border-bottom: 1px solid var(--fluent-colorNeutralStroke2); }
:scope .keel-tab {
  position: relative;
  border: 0;
  border-radius: var(--fluent-borderRadiusMedium) var(--fluent-borderRadiusMedium) 0 0;
  color: var(--fluent-colorNeutralForeground2);
  font-size: 14px;
}
:scope .keel-tab::after {
  content: '';
  position: absolute;
  left: 10px;
  right: 10px;
  bottom: 0;
  height: var(--fluent-strokeWidthThicker);
  border-radius: var(--fluent-borderRadiusCircular);
  background: transparent;
}
:scope .keel-tab:hover { background: transparent; color: var(--fluent-colorNeutralForeground2Hover); }
:scope .keel-tab:hover::after { background: var(--fluent-colorNeutralStroke1Hover); }
:scope .keel-tab[data-active] { color: var(--fluent-colorNeutralForeground1); background: transparent; border: 0; margin-bottom: 0; padding-bottom: 2px; font-weight: 600; }
:scope .keel-tab[data-active]::after { background: var(--fluent-colorCompoundBrandStroke); }
:scope .keel-tab-dirty { background: var(--fluent-colorCompoundBrandForeground1); }

/* Lookup popup grid (DataGrid-like rows, brand-tinted active row), multi-column dropdown options, filter builder groups and chip. */
:scope .keel-lookup-table thead th { font-weight: 600; color: var(--fluent-colorNeutralForeground1); border-bottom: 1px solid var(--fluent-colorNeutralStroke2); }
:scope .keel-lookup-table td { color: var(--fluent-colorNeutralForeground1); border-bottom: 1px solid var(--fluent-colorNeutralStroke2); }
:scope .keel-lookup-table tbody tr[data-active] > td { background: var(--keel-grid-row-selected); }
:scope .keel-lookup-option { color: var(--fluent-colorNeutralForeground1); }
:scope .keel-filter-group { border-color: var(--fluent-colorNeutralStroke2); border-radius: var(--fluent-borderRadiusMedium); }
:scope .keel-filter-chip { border-radius: var(--fluent-borderRadiusCircular); font-weight: 400; }

/* Navigation captions: Caption1Strong, no tracking. */
:scope .keel-nav-group { letter-spacing: 0; font-size: 12px; line-height: 16px; font-weight: 600; text-transform: none; }

/* Split detail view divider. */
:scope .keel-split-divider { border-left-color: var(--fluent-colorNeutralStroke2); }
:scope .keel-split-divider:hover, :scope .keel-split-divider:focus-visible { border-left-color: var(--fluent-colorCompoundBrandStroke); }

/* Scrollbars in the neutral stroke color. */
:scope .keel-grid-scroll, :scope .keel-tree-scroll { scrollbar-color: var(--fluent-colorNeutralStroke1) transparent; }

/* Reduced motion: no transitions or animations (Fluent's motion tokens are skipped entirely). */
@media (prefers-reduced-motion: reduce) {
  :scope *, :scope *::before, :scope *::after {
    transition-duration: 0ms !important;
    animation-duration: 0ms !important;
    animation-iteration-count: 1 !important;
  }
}
`
