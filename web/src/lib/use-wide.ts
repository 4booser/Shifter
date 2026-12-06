'use client';

import { useCallback, useSyncExternalStore } from 'react';

/** Whether there is room for a table. Asked here and not left to CSS, because drawing both layouts and hiding one is two thousand buttons nobody sees. */
export function useWide(minWidth = '48rem'): boolean {
  const query = `(min-width: ${minWidth})`;
  const subscribe = useCallback(
    (changed: () => void) => {
      const list = matchMedia(query);

      list.addEventListener('change', changed);

      return () => list.removeEventListener('change', changed);
    },
    [query],
  );

  return useSyncExternalStore(subscribe, () => matchMedia(query).matches, () => true);
}
