import path from 'node:path';
import { defineConfig } from 'vitest/config';

const shared = (...parts: string[]) =>
  path.resolve(import.meta.dirname, '..', 'shared', ...parts);

/*
 * Exact patterns, not prefixes, and ahead of the general '@'.
 *
 * Vite takes the first alias that matches, and a plain '@/lib/mono' would
 * also swallow '@/lib/mono-api' — which stays a web file and knows about
 * fetch. Anchored regexes keep «the shared arithmetic» and «this client's
 * own code around it» apart even though they share a name.
 */
export default defineConfig({
  // tsconfig keeps JSX for Next to compile; a spec that imports a component has
  // nobody else to do it.
  oxc: { jsx: { runtime: 'automatic' } },
  // Every file is compiled with the site's own tsconfig, also the phone's
  // dictionary a spec reads: the nearest one to it, mobile/tsconfig.json,
  // extends expo's, and the job that runs these specs has no mobile packages.
  tsconfig: path.resolve(import.meta.dirname, 'tsconfig.json'),
  resolve: {
    alias: [
      { find: /^@\/lib\/mono\/mono$/, replacement: shared('mono', 'mono') },
      { find: /^@\/lib\/mono\/mono-work$/, replacement: shared('mono', 'mono-work') },
      { find: /^@\/lib\/mono\/mono-insights$/, replacement: shared('mono', 'mono-insights') },
      { find: /^@\/lib\/mono\/mono-rules$/, replacement: shared('mono', 'mono-rules') },
      { find: /^@\/lib\/mono\/mono-shape$/, replacement: shared('mono', 'mono-shape') },
      { find: /^@\/lib\/mono\/spend-viz$/, replacement: shared('mono', 'spend-viz') },
      { find: /^@\/lib\/mono\/mono-export$/, replacement: shared('mono', 'mono-export') },
      { find: /^@\/lib\/mono\/demo$/, replacement: shared('mono', 'mono-demo') },
      { find: /^@\/lib\/stats\/year-heat$/, replacement: shared('stats', 'year-heat') },
      { find: /^@\/lib\/i18n\/uk-common$/, replacement: shared('i18n', 'uk-common') },
      { find: /^@\/lib\/import\/ics$/, replacement: shared('calendar', 'ics') },
      { find: /^@\/lib\/calendar\/earned$/, replacement: shared('calendar', 'earned') },
      { find: /^@\/lib\/roster\/rules$/, replacement: shared('roster', 'roster-rules') },
      { find: /^@\/lib\/auth\/session$/, replacement: shared('auth', 'session') },
      { find: /^@\/lib\/auth\/password-rules$/, replacement: shared('auth', 'password-rules') },
      { find: /^@\/lib\/auth\/signup-names$/, replacement: shared('auth', 'signup-names') },
      { find: /^@\/lib\/navigation\/own-path$/, replacement: shared('navigation', 'own-path') },
      { find: /^@\/lib\/money\/money$/, replacement: shared('money', 'money') },
      { find: /^@\/lib\/goals\/goal-target$/, replacement: shared('goals', 'goal-target') },
      { find: /^@\/lib\/time\/shift-window$/, replacement: shared('time', 'shift-window') },
      { find: /^@\/lib\/api\/schema$/, replacement: shared('api', 'schema') },
      { find: '@', replacement: path.resolve(import.meta.dirname, 'src') },
    ],
  },
  test: {
    include: ['tests/**/*.spec.ts'],
    environment: 'node',
    globals: true,
    // Moves the clock ahead when SHIFTER_TEST_DAYS_AHEAD says so, and is
    // otherwise empty. See the file.
    setupFiles: ['tests/setup/clock.ts'],
  },
});
