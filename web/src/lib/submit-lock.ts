'use client';

import { useRef, useState } from 'react';

/*
 * One send at a time from a form.
 *
 * A dialog that closes only once the server has answered can be sent twice
 * by a double click or a quick second tap, and every POST behind such a
 * dialog creates a row: two payouts recorded, two places, two templates. A
 * disabled button does not stop it on its own — the second click lands in the
 * same tick, before React has drawn the button disabled — so the lock is a
 * plain variable that the first click takes synchronously, and state only
 * follows it for the button's look.
 */

export interface SubmitLock {
  /** Whether a send is under way. */
  readonly held: boolean;
  /**
   * Runs the send unless one is already running, and then does nothing and
   * gives back undefined. The lock opens again when the send ends, failed or
   * not; keepOnSuccess leaves it shut after a send that worked, for a form
   * that is about to go away and must not be sent again on its way out.
   */
  run<T>(send: () => Promise<T>, options?: { keepOnSuccess?: boolean }): Promise<T | undefined>;
}

export function createSubmitLock(onChange: (held: boolean) => void = () => {}): SubmitLock {
  let held = false;

  const set = (value: boolean) => {
    held = value;
    onChange(value);
  };

  return {
    get held() {
      return held;
    },
    async run(send, options) {
      if (held) return undefined;

      set(true);

      let worked = false;

      try {
        const result = await send();

        worked = true;

        return result;
      } finally {
        if (!(worked && options?.keepOnSuccess)) set(false);
      }
    },
  };
}

/** The lock for one form, with busy for the button's disabled state and its «Saving…». */
export function useSubmitLock(): { busy: boolean; run: SubmitLock['run'] } {
  const [busy, setBusy] = useState(false);
  const lock = useRef<SubmitLock | null>(null);

  lock.current ??= createSubmitLock(setBusy);

  return { busy, run: lock.current.run };
}
