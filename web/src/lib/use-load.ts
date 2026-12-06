'use client';

import { DependencyList, useCallback, useEffect, useState } from 'react';

import { isAbort } from '@/lib/api/http';

export type LoadState<T> =
  /** On the way. `data` is what the last key returned, if anything did, for a page that keeps it on screen meanwhile. */
  | { status: 'loading'; data: T | null; error: null }
  | { status: 'ready'; data: T; error: null }
  | { status: 'error'; data: T | null; error: unknown };

/**
 * Loads data for a key that changes — a period, a range of dates — and keeps
 * only the answer for the key on screen now. A read for an earlier key is
 * cancelled the moment the key changes, so a slow answer for "all time" can no
 * longer land after the quick one for "this month" and replace it, and a
 * cancelled read is never reported as an error.
 *
 * `retry` reads the current key again.
 */
export function useLoad<T>(
  load: (signal: AbortSignal) => Promise<T>,
  deps: DependencyList,
): LoadState<T> & { retry: () => void } {
  const [state, setState] = useState<LoadState<T>>({ status: 'loading', data: null, error: null });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;

    setState((was) => (was.status === 'loading' ? was : { status: 'loading', data: was.data, error: null }));

    load(signal).then(
      (data) => {
        if (!signal.aborted) setState({ status: 'ready', data, error: null });
      },
      (error: unknown) => {
        if (signal.aborted || isAbort(error)) return;

        setState((was) => ({ status: 'error', data: was.data, error }));
      },
    );

    return () => controller.abort();
    // The caller's key decides when to read again, as with useEffect.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, attempt]);

  const retry = useCallback(() => setAttempt((count) => count + 1), []);

  return { ...state, retry };
}
