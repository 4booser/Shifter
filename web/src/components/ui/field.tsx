import { useId, type ReactNode } from 'react';

/** What a field hands to the control inside it, so the control is named, described and marked by the same field. */
export interface FieldControl {
  id: string;
  'aria-invalid': true | undefined;
  'aria-describedby': string | undefined;
  'aria-required': true | undefined;
}

/**
 * A labelled control with its hint and its error under it.
 *
 * The label is a real <label for>, so the field is named by what it is
 * rather than by a placeholder example that disappears as soon as somebody
 * types. The hint and the error are tied to the control with
 * aria-describedby, and an error marks it aria-invalid, so a screen reader
 * says which field is wrong and why, where a banner over the form only said
 * that something was.
 *
 * The words come in already translated: this file reads no settings, so a
 * test can render it as it is.
 */
export function Field({
  label,
  hideLabel = false,
  note,
  hint,
  error,
  required = false,
  className,
  children,
}: {
  label: string;
  /** Keep the name for assistive technology where the layout has no room for a visible label. */
  hideLabel?: boolean;
  /** A word after the label, such as «optional». */
  note?: string;
  hint?: ReactNode;
  /** Shown under the control and announced with it; nothing when the field is fine. */
  error?: string | null;
  required?: boolean;
  className?: string;
  children: (control: FieldControl) => ReactNode;
}) {
  const id = useId();
  const hintId = `${id}-hint`;
  const errorId = `${id}-error`;
  const invalid = error !== undefined && error !== null && error !== '';
  const describedBy = [invalid ? errorId : null, hint ? hintId : null].filter(Boolean).join(' ');

  return (
    <div className={className}>
      <label htmlFor={id} className={hideLabel ? 'sr-only' : 'field-label'}>
        {label}
        {note && <span className="font-normal text-faint"> · {note}</span>}
      </label>
      {children({
        id,
        'aria-invalid': invalid ? true : undefined,
        'aria-describedby': describedBy === '' ? undefined : describedBy,
        'aria-required': required ? true : undefined,
      })}
      {invalid && (
        <span id={errorId} className="field-error mt-1 block">
          {error}
        </span>
      )}
      {hint && (
        <span id={hintId} className="field-hint mt-1 block">
          {hint}
        </span>
      )}
    </div>
  );
}

/** Moves focus to the first control in the form that says it is wrong. */
export function focusFirstInvalid(form: HTMLElement | null): boolean {
  const first = form?.querySelector<HTMLElement>('[aria-invalid="true"]') ?? null;

  first?.focus();

  return first !== null;
}
