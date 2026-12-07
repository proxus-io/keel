/**
 * Fluent 2 anatomy and states of Mantine's controls: buttons, icon buttons, inputs (with the accessible bottom stroke and the brand
 * underline on focus), dropdown triggers, checkboxes, radios, switches, segmented controls and badges. Part of the preset stylesheet:
 * every rule runs inside `@scope ([data-keel-theme='fluent'])` (see KeelThemeSpec.stylesheet). Colors are `--fluent-*` tokens.
 */
export const controlsCss = /* css */ `
/* Focus indicator: Fluent's 2 px outer stroke (StrokeFocus2) with a 1 px inner stroke (StrokeFocus1). */
:scope .mantine-focus-auto:focus-visible,
:scope .mantine-focus-always:focus,
:scope .mantine-UnstyledButton-root:focus-visible,
:scope .keel-row-link:focus-visible {
  outline: var(--fluent-strokeWidthThick) solid var(--fluent-colorStrokeFocus2);
  outline-offset: 0;
  box-shadow: inset 0 0 0 1px var(--fluent-colorStrokeFocus1);
}

/* Buttons: medium 32 px, Body1Strong; small (compact) 24 px Caption1; large 40 px. No press translation, pressed colors instead. */
:scope .mantine-Button-root {
  font-weight: 600;
  min-width: 96px;
  line-height: 20px;
  transition: background-color var(--fluent-durationFaster) var(--fluent-curveEasyEase), border-color var(--fluent-durationFaster) var(--fluent-curveEasyEase), color var(--fluent-durationFaster) var(--fluent-curveEasyEase);
}
:scope .mantine-Button-root[data-size^='compact'] { min-width: 64px; font-weight: 400; line-height: 16px; }
:scope .mantine-Button-root:active:not([data-loading]),
:scope .mantine-ActionIcon-root:active:not([data-loading]) { transform: none; }
/* Hover stroke and pressed colors of the appearance (set by the Button / ActionIcon vars; colored buttons keep Mantine's). */
:scope .mantine-Button-root:hover:not(:disabled, [data-disabled], [data-loading]) { border: var(--fluent-hover-bd, var(--button-bd)); }
:scope .mantine-Button-root:active:not(:disabled, [data-disabled], [data-loading]) {
  background: var(--fluent-pressed-bg, var(--button-hover));
  border: var(--fluent-pressed-bd, var(--button-bd));
}
:scope .mantine-ActionIcon-root:hover:not(:disabled, [data-disabled], [data-loading]) { border: var(--fluent-hover-bd, var(--ai-bd)); }
:scope .mantine-ActionIcon-root:active:not(:disabled, [data-disabled], [data-loading]) {
  background: var(--fluent-pressed-bg, var(--ai-hover));
  border: var(--fluent-pressed-bd, var(--ai-bd));
}
:scope .mantine-Button-root:is(:disabled, [data-disabled]):not([data-loading]),
:scope .mantine-ActionIcon-root:is(:disabled, [data-disabled]):not([data-loading]) {
  background: var(--fluent-colorNeutralBackgroundDisabled);
  border: 1px solid var(--fluent-colorNeutralStrokeDisabled);
  color: var(--fluent-colorNeutralForegroundDisabled);
}
:scope .mantine-Button-root:is([data-variant='subtle'], [data-variant='transparent']):is(:disabled, [data-disabled]),
:scope .mantine-ActionIcon-root:is([data-variant='subtle'], [data-variant='transparent']):is(:disabled, [data-disabled]) { background: transparent; border-color: transparent; }
:scope .mantine-Button-section svg, :scope .mantine-ActionIcon-icon svg { color: inherit; }

/* Inputs: 1 px neutral stroke, accessible bottom stroke, 2 px brand underline growing from the center on focus. */
:scope .mantine-Input-wrapper { --input-padding: 11px; --input-radius: var(--mantine-radius-default); }
:scope .mantine-Input-wrapper[data-variant='default'] {
  --input-bg: var(--fluent-colorNeutralBackground1);
  --input-bd: var(--fluent-colorNeutralStroke1);
  --input-bd-focus: var(--fluent-colorNeutralStroke1Pressed);
  --input-color: var(--fluent-colorNeutralForeground1);
  --input-placeholder-color: var(--fluent-colorNeutralForeground4);
  --input-section-color: var(--fluent-colorNeutralForeground3);
  --input-disabled-bg: transparent;
  --input-disabled-color: var(--fluent-colorNeutralForegroundDisabled);
}
:scope .mantine-Input-wrapper[data-variant='default'] .mantine-Input-input,
:scope .mantine-Input-wrapper[data-variant='default'] .mantine-PillsInput-input {
  border-bottom-color: var(--fluent-colorNeutralStrokeAccessible);
  line-height: 20px;
}
:scope .mantine-Input-wrapper[data-variant='default'] .mantine-Input-input:hover:not(:focus, :focus-within, :disabled, [data-disabled], [data-error]) {
  border-color: var(--fluent-colorNeutralStroke1Hover);
  border-bottom-color: var(--fluent-colorNeutralStrokeAccessibleHover);
}
:scope .mantine-Input-wrapper[data-variant='default'] .mantine-Input-input:is(:focus, :focus-within):not([data-error]) {
  border-color: var(--fluent-colorNeutralStroke1Pressed);
  border-bottom-color: var(--fluent-colorNeutralStrokeAccessiblePressed);
}
:scope .mantine-Input-wrapper[data-variant='default'] .mantine-Input-input:is(:disabled, [data-disabled]) {
  border-color: var(--fluent-colorNeutralStrokeDisabled);
  opacity: 1;
}
:scope .mantine-Input-wrapper[data-variant='default'] .mantine-Input-input[data-error] {
  --input-bd: var(--fluent-colorPaletteRedBorder2);
  border-color: var(--fluent-colorPaletteRedBorder2);
  color: var(--fluent-colorNeutralForeground1);
}
:scope .mantine-Input-wrapper[data-variant='default'] .mantine-Input-input[data-error]::placeholder { color: var(--fluent-colorNeutralForeground4); }
:scope .mantine-Input-wrapper[data-variant='default']::after {
  content: '';
  position: absolute;
  inset: auto 0 0 0;
  height: var(--fluent-strokeWidthThick);
  border-bottom-left-radius: var(--input-radius);
  border-bottom-right-radius: var(--input-radius);
  background: var(--fluent-colorCompoundBrandStroke);
  transform: scaleX(0);
  transition: transform var(--fluent-durationFast) var(--fluent-curveAccelerateMid);
  pointer-events: none;
  z-index: 2;
}
:scope .mantine-Input-wrapper[data-variant='default']:focus-within:not(:has(> [data-disabled], > :disabled, > [data-read-only], > [readonly]))::after {
  transform: scaleX(1);
  transition: transform var(--fluent-durationNormal) var(--fluent-curveDecelerateMid);
}
:scope .mantine-Input-wrapper[data-variant='default']:has(> [data-error])::after { background: var(--fluent-colorPaletteRedBorder2); }
:scope .mantine-Input-section { color: var(--fluent-colorNeutralForeground3); }
:scope .mantine-InputWrapper-label { font-weight: 400; line-height: 20px; margin-bottom: 2px; color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-InputWrapper-required { padding-inline-start: 4px; }
:scope .mantine-InputWrapper-description { line-height: 16px; color: var(--fluent-colorNeutralForeground3); }
:scope .mantine-InputWrapper-error { line-height: 16px; color: var(--fluent-colorPaletteRedForeground1); }
:scope .mantine-Textarea-input, :scope .mantine-JsonInput-input { line-height: 20px; }
:scope .mantine-Pill-root { border-radius: var(--fluent-borderRadiusMedium); background: var(--fluent-colorNeutralBackground3); font-size: 12px; }

/* Checkbox: 16 px square, 2 px radius, accessible stroke; checked = compound brand. */
:scope .mantine-Checkbox-input { border: 1px solid var(--fluent-colorNeutralStrokeAccessible); background: transparent; }
:scope .mantine-Checkbox-input:hover:not(:checked, [data-indeterminate], :disabled) { border-color: var(--fluent-colorNeutralStrokeAccessibleHover); }
:scope .mantine-Checkbox-input:is(:checked, [data-indeterminate]):not(:disabled) { border-color: var(--checkbox-color); background: var(--checkbox-color); }
:scope .mantine-Checkbox-input:disabled { border-color: var(--fluent-colorNeutralStrokeDisabled); background: transparent; }
:scope .mantine-Checkbox-label, :scope .mantine-Radio-label, :scope .mantine-Switch-label { font-size: 14px; line-height: 20px; padding-inline-start: 8px; color: var(--fluent-colorNeutralForeground1); }
:scope .mantine-Checkbox-description, :scope .mantine-Radio-description, :scope .mantine-Switch-description { font-size: 12px; padding-inline-start: 8px; color: var(--fluent-colorNeutralForeground3); }

/* Radio: 16 px circle with an accessible stroke; checked = brand stroke and a 10 px brand dot. */
:scope .mantine-Radio-radio { border: 1px solid var(--fluent-colorNeutralStrokeAccessible); background: transparent; }
:scope .mantine-Radio-radio:checked { border-color: var(--fluent-colorCompoundBrandStroke); background: transparent; }
:scope .mantine-Radio-icon { color: var(--fluent-colorCompoundBrandForeground1); }
:scope .mantine-Radio-radio:hover:not(:checked, :disabled) { border-color: var(--fluent-colorNeutralStrokeAccessibleHover); }

/* Switch: 40 x 20 track; off = accessible stroke and thumb, on = compound brand track with an inverted thumb. */
:scope .mantine-Switch-track { border: 1px solid var(--fluent-colorNeutralStrokeAccessible); --switch-bg: transparent; }
:scope .mantine-Switch-thumb { --switch-thumb-bg: var(--fluent-colorNeutralStrokeAccessible); border: 0; inset-inline-start: var(--switch-thumb-start, 2px); }
:scope .mantine-Switch-thumb::before { display: none; }
:scope .mantine-Switch-input:checked + .mantine-Switch-track { border-color: transparent; --switch-bg: var(--switch-color); }
:scope .mantine-Switch-input:checked + .mantine-Switch-track .mantine-Switch-thumb { --switch-thumb-bg: var(--fluent-colorNeutralForegroundInverted); inset-inline-start: calc(100% - var(--switch-thumb-size) - 2px); }
:scope .mantine-Switch-input:disabled + .mantine-Switch-track { border-color: var(--fluent-colorNeutralStrokeDisabled); --switch-bg: transparent; }
:scope .mantine-Switch-input:disabled + .mantine-Switch-track .mantine-Switch-thumb { --switch-thumb-bg: var(--fluent-colorNeutralForegroundDisabled); }

/* Segmented control: an outlined group of 32 px toggle buttons; the selected one is brand-tinted. */
:scope .mantine-SegmentedControl-root {
  padding: 2px;
  background: var(--fluent-colorNeutralBackground1);
  border: 1px solid var(--fluent-colorNeutralStroke1);
  border-radius: var(--mantine-radius-default);
}
:scope .mantine-SegmentedControl-indicator {
  background: var(--fluent-colorBrandBackground2);
  box-shadow: none;
  border-radius: var(--fluent-borderRadiusSmall);
}
:scope .mantine-SegmentedControl-label { font-weight: 400; line-height: 20px; color: var(--fluent-colorNeutralForeground2); border-radius: var(--fluent-borderRadiusSmall); }
:scope .mantine-SegmentedControl-label:hover:not([data-active], [data-disabled]) { color: var(--fluent-colorNeutralForeground2Hover); background: var(--fluent-colorSubtleBackgroundHover); }
:scope .mantine-SegmentedControl-label[data-active] { color: var(--fluent-colorBrandForeground2); font-weight: 600; }
:scope .mantine-SegmentedControl-label[data-active]::before { background: var(--fluent-colorBrandBackground2); box-shadow: none; }

/* Badge: circular, Caption1Strong, no capitals. */
:scope .mantine-Badge-root { text-transform: none; font-weight: 600; letter-spacing: 0; line-height: 16px; }
:scope .mantine-Badge-root[data-variant='default'], :scope .mantine-Badge-root[data-variant='outline'] { background: transparent; border: 1px solid var(--fluent-colorNeutralStroke1); color: var(--fluent-colorNeutralForeground1); }

/* Links: brand link color, underline on hover. */
:scope .mantine-Anchor-root { color: var(--fluent-colorBrandForegroundLink); text-decoration: none; }
:scope .mantine-Anchor-root:hover { color: var(--fluent-colorBrandForegroundLinkHover); text-decoration: underline; }
:scope .mantine-Anchor-root:active { color: var(--fluent-colorBrandForegroundLinkPressed); }
`
