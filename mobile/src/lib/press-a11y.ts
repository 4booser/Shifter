import type { Role } from 'react-native';

/**
 * What a pressable control tells a screen reader about itself.
 *
 * Kept apart from the component, which needs a device to render, so the rule
 * can be checked on its own. It is written in aria-* props rather than
 * accessibilityState on purpose: React Native turns them into the native
 * state by itself, and react-native-web drops accessibilityState entirely —
 * a «selected» written that way never reached a browser.
 */
export interface PressAnnounce {
  /** What it is. A button unless it says otherwise or carries a choice. */
  role?: Role;
  /**
   * One option of several, picked or not: a segment, a chip. Read as a radio
   * button, checked or not — the one role that says both on every platform:
   * iOS has no trait for a tab and drops «button» from one, while for «radio»
   * React Native adds «radio button» and «checked» to what VoiceOver says.
   */
  selected?: boolean;
  /** Something switched on or off by itself: a day in a week, a toggle. Read as a checkbox. */
  checked?: boolean;
  accessibilityLabel?: string;
  accessibilityHint?: string;
}

export interface PressA11yProps {
  role: Role;
  'aria-checked'?: boolean;
  accessibilityLabel?: string;
  accessibilityHint?: string;
}

export function pressA11y({
  role,
  selected,
  checked,
  accessibilityLabel,
  accessibilityHint,
}: PressAnnounce): PressA11yProps {
  // A plain button cannot say it is the one picked — web screen readers
  // ignore aria-selected on it — so a control that carries a choice takes a
  // role that can, and says it the way that role does: aria-checked.
  const props: PressA11yProps = {
    role: role ?? (selected !== undefined ? 'radio' : checked !== undefined ? 'checkbox' : 'button'),
  };

  if (selected !== undefined || checked !== undefined) props['aria-checked'] = selected ?? checked;
  if (accessibilityLabel !== undefined) props.accessibilityLabel = accessibilityLabel;
  if (accessibilityHint !== undefined) props.accessibilityHint = accessibilityHint;

  return props;
}
