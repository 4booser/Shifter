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
  /** One option of several, picked or not: a segment, a chip. Read as a tab. */
  selected?: boolean;
  /** Something switched on or off by itself: a day in a week, a toggle. Read as a checkbox. */
  checked?: boolean;
  accessibilityLabel?: string;
  accessibilityHint?: string;
}

export interface PressA11yProps {
  role: Role;
  'aria-selected'?: boolean;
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
  // aria-selected on a plain button is ignored by web screen readers, so a
  // control that carries a choice takes a role that can say it.
  const props: PressA11yProps = {
    role: role ?? (selected !== undefined ? 'tab' : checked !== undefined ? 'checkbox' : 'button'),
  };

  if (selected !== undefined) props['aria-selected'] = selected;
  if (checked !== undefined) props['aria-checked'] = checked;
  if (accessibilityLabel !== undefined) props.accessibilityLabel = accessibilityLabel;
  if (accessibilityHint !== undefined) props.accessibilityHint = accessibilityHint;

  return props;
}
