/**
 * Fluent 2 anatomy of Mantine's surfaces and navigation: menus, listboxes, popovers, tooltips, dialogs, drawers, toasts, message bars,
 * cards, tabs (underline indicator), accordions, breadcrumbs, the date picker, tables and the navigation rail. Scoped like controlsCss.
 */
export const surfacesCss = /* css */ `
/* Flyouts: menu, listbox (select / multi-select / lookup) and popover share Fluent's popover surface. */
:scope .mantine-Menu-dropdown,
:scope .mantine-Popover-dropdown,
:scope .mantine-Combobox-dropdown {
  background: var(--fluent-colorNeutralBackground1);
  border: 1px solid transparent;
  border-radius: var(--fluent-borderRadiusMedium);
  box-shadow: var(--fluent-shadow16);
  color: var(--fluent-colorNeutralForeground1);
}
:scope .mantine-Menu-dropdown, :scope .mantine-Combobox-dropdown { padding: 4px; }
:scope .mantine-Popover-dropdown { padding: 12px; }
:scope .mantine-Menu-item {
  min-height: 32px;
  padding: 6px 8px;
  font-size: 14px;
  line-height: 20px;
  border-radius: var(--fluent-borderRadiusMedium);
  color: var(--fluent-colorNeutralForeground2);
}
:scope .mantine-Menu-item:where(:hover, [data-hovered]):not([data-disabled]) {
  background: var(--fluent-colorNeutralBackground1Hover);
  color: var(--fluent-colorNeutralForeground2Hover);
}
:scope .mantine-Menu-item:active:not([data-disabled]) { background: var(--fluent-colorNeutralBackground1Pressed); }
:scope .mantine-Menu-item[data-disabled] { color: var(--fluent-colorNeutralForegroundDisabled); opacity: 1; }
:scope .mantine-Menu-itemSection { color: var(--fluent-colorNeutralForeground2); }
:scope .mantine-Menu-item:where(:hover, [data-hovered]) .mantine-Menu-itemSection { color: var(--fluent-colorNeutralForeground2BrandHover); }
:scope .mantine-Menu-label {
  font-size: 12px;
  line-height: 16px;
  font-weight: 600;
  color: var(--fluent-colorNeutralForeground3);
  padding: 8px 8px 4px;
}
:scope .mantine-Menu-divider { border-color: var(--fluent-colorNeutralStroke2); margin: 4px -4px; }
:scope .mantine-Combobox-option { border-radius: var(--fluent-borderRadiusMedium); line-height: 20px; color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-Combobox-option:hover:not([data-combobox-disabled]) { background: var(--fluent-colorNeutralBackground1Hover); }
:scope .mantine-Combobox-option[data-combobox-selected] { background: var(--fluent-colorNeutralBackground1Selected); color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-Combobox-option[data-checked] { font-weight: 600; }
:scope .mantine-Combobox-groupLabel { font-size: 12px; font-weight: 600; color: var(--fluent-colorNeutralForeground3); }
:scope .mantine-Combobox-empty { font-size: 14px; color: var(--fluent-colorNeutralForeground3); }

/* Tooltip: Fluent's normal appearance (neutral surface, shadow16, Caption1). */
:scope .mantine-Tooltip-tooltip {
  font-size: 12px;
  line-height: 16px;
  padding: 4px 11px 6px;
  max-width: 240px;
  box-shadow: var(--fluent-shadow16);
  border: 1px solid transparent;
}

/* Dialog: 8 px radius, shadow64, 24 px padding, Subtitle1 title. */
:scope .mantine-Modal-content {
  border-radius: var(--fluent-borderRadiusXLarge);
  box-shadow: var(--fluent-shadow64);
  background: var(--fluent-colorNeutralBackground1);
}
:scope .mantine-Modal-header, :scope .mantine-Drawer-header { background: var(--fluent-colorNeutralBackground1); }
:scope .mantine-Modal-title, :scope .mantine-Drawer-title { font-size: 20px; line-height: 28px; font-weight: 600; }
:scope .mantine-Modal-overlay, :scope .mantine-Drawer-overlay { background: var(--fluent-colorBackgroundOverlay); backdrop-filter: none; }
:scope .mantine-Drawer-content { box-shadow: var(--fluent-shadow64); background: var(--fluent-colorNeutralBackground1); }
:scope .mantine-Modal-close, :scope .mantine-Drawer-close { color: var(--fluent-colorNeutralForeground2); border-radius: var(--fluent-borderRadiusMedium); }
:scope .mantine-Modal-close:hover, :scope .mantine-Drawer-close:hover { background: var(--fluent-colorSubtleBackgroundHover); }

/* Toasts: neutral surface, shadow8, Body1Strong title; the intent shows as a colored status dot instead of a side bar. */
:scope .mantine-Notification-root {
  background: var(--fluent-colorNeutralBackground1);
  border: 1px solid transparent;
  border-radius: var(--fluent-borderRadiusMedium);
  box-shadow: var(--fluent-shadow8);
  padding: 12px 12px 12px 40px;
}
:scope .mantine-Notification-root:not([data-with-icon])::before {
  top: 14px;
  bottom: auto;
  inset-inline-start: 14px;
  width: 16px;
  height: 16px;
  border-radius: 50%;
}
:scope .mantine-Notification-root[data-with-icon] { padding-inline-start: 12px; }
:scope .mantine-Notification-title { font-size: 14px; line-height: 20px; font-weight: 600; color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-Notification-description { font-size: 14px; line-height: 20px; color: var(--fluent-colorNeutralForeground1); }

/* Message bar (Alert): intent background and stroke, Body1 text in the neutral foreground, intent-colored icon and title. */
:scope .mantine-Alert-root { padding: 8px 12px; }
:scope .mantine-Alert-title { font-size: 14px; line-height: 20px; font-weight: 600; color: var(--fluent-colorNeutralForeground1); margin-bottom: 2px; }
:scope .mantine-Alert-message { font-size: 14px; line-height: 20px; color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-Alert-icon { color: var(--alert-color); width: 20px; height: 20px; margin-inline-end: 8px; }

/* Cards and papers: neutral surface, 4 px radius, Stroke2 outline when bordered. */
:scope .mantine-Paper-root { --paper-border-color: var(--fluent-colorNeutralStroke2); background: var(--fluent-colorNeutralBackground1); }
:scope .mantine-Card-root { box-shadow: var(--fluent-shadow4); border-radius: var(--fluent-borderRadiusMedium); }

/* Tab list: no base line; the selected tab gets a 3 px circular brand indicator, hovered tabs a neutral one. */
:scope .mantine-Tabs-list::before { display: none; }
:scope .mantine-Tabs-tab {
  font-size: 14px;
  line-height: 20px;
  padding: 10px 10px;
  color: var(--fluent-colorNeutralForeground2);
  background: transparent;
  border: 0;
  border-radius: var(--fluent-borderRadiusMedium);
  position: relative;
}
:scope .mantine-Tabs-tab::after {
  content: '';
  position: absolute;
  left: 10px;
  right: 10px;
  bottom: 0;
  height: var(--fluent-strokeWidthThicker);
  border-radius: var(--fluent-borderRadiusCircular);
  background: transparent;
}
:scope .mantine-Tabs-tab:hover:not([data-active], :disabled) { color: var(--fluent-colorNeutralForeground2Hover); background: transparent; }
:scope .mantine-Tabs-tab:hover:not([data-active], :disabled)::after { background: var(--fluent-colorNeutralStroke1Hover); }
:scope .mantine-Tabs-tab[data-active] { color: var(--fluent-colorNeutralForeground1); font-weight: 600; border: 0; background: transparent; }
:scope .mantine-Tabs-tab[data-active]::after { background: var(--fluent-colorCompoundBrandStroke); }
:scope .mantine-Tabs-tabSection { color: var(--fluent-colorNeutralForeground2); }
:scope .mantine-Tabs-tab[data-active] .mantine-Tabs-tabSection { color: var(--fluent-colorCompoundBrandForeground1); }

/* Accordion: Body1 headers, chevron in the neutral foreground, Stroke2 separators. */
:scope .mantine-Accordion-item { border-color: var(--fluent-colorNeutralStroke2); }
:scope .mantine-Accordion-control { font-size: 14px; line-height: 20px; min-height: 44px; }
:scope .mantine-Accordion-control:hover { background: var(--fluent-colorSubtleBackgroundHover); }
:scope .mantine-Accordion-label { padding: 12px 0; }

/* Breadcrumbs: Body1, the current item in Body1Strong, chevron separators in Foreground3. */
:scope .mantine-Breadcrumbs-breadcrumb { font-size: 14px; line-height: 20px; color: var(--fluent-colorNeutralForeground2); }
:scope .mantine-Breadcrumbs-breadcrumb:last-child { color: var(--fluent-colorNeutralForeground1); font-weight: 600; }
:scope .mantine-Breadcrumbs-separator { color: var(--fluent-colorNeutralForeground3); }

/* Date picker: Fluent calendar (Caption1 week days, 28 px day cells, brand-filled selected day, brand-ringed today). */
:scope .mantine-DatePicker-calendarHeaderLevel, :scope .mantine-CalendarHeader-calendarHeaderLevel,
:scope [class*='mantine-'][class*='-calendarHeaderLevel'] { font-size: 14px; font-weight: 600; }
:scope [class*='mantine-'][class*='-weekday'] { font-size: 12px; color: var(--fluent-colorNeutralForeground3); }
:scope [class*='mantine-'][class*='-day'][data-today]:not([data-selected]) { color: var(--fluent-colorBrandForeground1); font-weight: 600; box-shadow: inset 0 0 0 1px var(--fluent-colorBrandStroke1); }
:scope [class*='mantine-'][class*='-day'][data-selected] { background: var(--fluent-colorBrandBackground); color: var(--fluent-colorNeutralForegroundOnBrand); }
:scope [class*='mantine-'][class*='-day']:hover:not([data-selected], [data-disabled]) { background: var(--fluent-colorSubtleBackgroundHover); }
:scope [class*='mantine-'][class*='-day'][data-weekend]:not([data-selected]) { color: var(--fluent-colorNeutralForeground1); }
:scope [class*='mantine-'][class*='-day'][data-outside]:not([data-selected]) { color: var(--fluent-colorNeutralForeground4); }

/* Mantine tables (admin pages): Fluent table rows (Stroke2 dividers, subtle hover). */
:scope .mantine-Table-table { font-size: 14px; --table-border-color: var(--fluent-colorNeutralStroke2); }
:scope .mantine-Table-th { font-weight: 600; color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-Table-tr:hover > .mantine-Table-td { background: var(--fluent-colorSubtleBackgroundHover); }

/* Navigation rail (NavLink): 40 px items, Body1, a 3 px brand pill on the selected item. */
:scope .mantine-NavLink-root {
  min-height: var(--keel-nav-item-height);
  padding: 10px 8px;
  border-radius: var(--fluent-borderRadiusMedium);
  color: var(--fluent-colorNeutralForeground2);
  position: relative;
}
:scope .mantine-NavLink-root:hover { background: var(--fluent-colorNeutralBackground4Hover); color: var(--fluent-colorNeutralForeground2Hover); }
:scope .mantine-NavLink-root:active { background: var(--fluent-colorNeutralBackground4Pressed); }
:scope .mantine-NavLink-root[data-active], :scope .mantine-NavLink-root[data-active]:hover {
  background: var(--fluent-colorNeutralBackground4Selected);
  color: var(--fluent-colorNeutralForeground1);
}
:scope .mantine-NavLink-root[data-active]::before {
  content: '';
  position: absolute;
  inset-inline-start: 0;
  top: 50%;
  width: 4px;
  height: 20px;
  transform: translateY(-50%);
  border-radius: var(--fluent-borderRadiusCircular);
  background: var(--fluent-colorCompoundBrandForeground1);
}
:scope .mantine-NavLink-label { font-size: 14px; line-height: 20px; }
:scope .mantine-NavLink-root[data-active] .mantine-NavLink-label { font-weight: 600; }
:scope .mantine-NavLink-section { color: inherit; }
:scope .mantine-NavLink-root[data-active] .mantine-NavLink-section[data-position='left'] { color: var(--fluent-colorCompoundBrandForeground1); }
:scope .mantine-AppShell-navbar { background: var(--fluent-colorNeutralBackground4); border-color: transparent; }
:scope .mantine-AppShell-header { background: var(--fluent-colorNeutralBackground4); border-color: transparent; }
:scope .mantine-AppShell-main { background: var(--fluent-colorNeutralBackground1); }

/* Other small parts. */
:scope .mantine-Code-root { font-size: 12px; background: var(--fluent-colorNeutralBackground3); border-radius: var(--fluent-borderRadiusSmall); color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-Kbd-root { font-size: 12px; border-radius: var(--fluent-borderRadiusSmall); border-color: var(--fluent-colorNeutralStroke1); }
:scope .mantine-Progress-root { --progress-size: 4px; background: var(--fluent-colorNeutralBackground6); border-radius: var(--fluent-borderRadiusCircular); }
:scope .mantine-Progress-section { border-radius: var(--fluent-borderRadiusCircular); }
:scope .mantine-Avatar-root { font-weight: 600; }
:scope .mantine-Divider-root { --divider-color: var(--fluent-colorNeutralStroke2); }
:scope .mantine-Stepper-stepLabel { font-size: 14px; font-weight: 600; }
:scope .mantine-Stepper-stepDescription { font-size: 12px; color: var(--fluent-colorNeutralForeground3); }
:scope .mantine-Fieldset-legend { font-size: 14px; font-weight: 600; }
:scope .mantine-Fieldset-root { border-color: var(--fluent-colorNeutralStroke2); border-radius: var(--fluent-borderRadiusMedium); }
`
