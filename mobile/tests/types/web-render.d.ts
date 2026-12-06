/*
 * The two modules the accessibility test draws a control with. Both ship
 * without types, and the test needs only these three names from them.
 */
declare module 'react-dom/server' {
  import type { ReactElement } from 'react';

  export function renderToStaticMarkup(element: ReactElement): string;
}

declare module 'react-native-web' {
  import type { ComponentType, ReactNode } from 'react';

  export const Pressable: ComponentType<{ children?: ReactNode }>;
  export const Text: ComponentType<{ children?: ReactNode }>;
}
