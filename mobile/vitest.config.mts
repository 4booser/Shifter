import path from 'node:path';
import { defineConfig } from 'vitest/config';

const shared = (...parts: string[]) =>
  path.resolve(import.meta.dirname, '..', 'shared', ...parts);

/**
 * The phone had no automated check beyond a typecheck, which leaves every
 * date bug to be found by somebody looking at a calendar and counting.
 * Only the pure helpers run here — anything that renders needs a device.
 *
 * The anchored patterns come first for the same reason as on the web: a
 * prefix alias on '@/lib/mono' would drag '@/lib/mono-api' out of this
 * project and into the shared folder, where fetch does not belong.
 */
export default defineConfig({
  resolve: {
    alias: [
      { find: /^@\/lib\/mono$/, replacement: shared('mono', 'mono') },
      { find: /^@\/lib\/mono-work$/, replacement: shared('mono', 'mono-work') },
      { find: /^@\/lib\/mono-insights$/, replacement: shared('mono', 'mono-insights') },
      { find: /^@\/lib\/mono-rules$/, replacement: shared('mono', 'mono-rules') },
      { find: /^@\/lib\/mono-shape$/, replacement: shared('mono', 'mono-shape') },
      { find: /^@\/lib\/spend-viz$/, replacement: shared('mono', 'spend-viz') },
      { find: /^@\/lib\/mono-export$/, replacement: shared('mono', 'mono-export') },
      { find: /^@\/lib\/mono-demo$/, replacement: shared('mono', 'mono-demo') },
      { find: /^@\/lib\/mono-flow$/, replacement: shared('mono', 'mono-flow') },
      { find: /^@\/lib\/year-heat$/, replacement: shared('stats', 'year-heat') },
      { find: /^@\/lib\/i18n\/uk-common$/, replacement: shared('i18n', 'uk-common') },
      { find: /^@\/lib\/ics$/, replacement: shared('calendar', 'ics') },
      { find: /^@\/lib\/earned$/, replacement: shared('calendar', 'earned') },
      { find: /^@\/lib\/roster-rules$/, replacement: shared('roster', 'roster-rules') },
      { find: /^@\/lib\/auth-session$/, replacement: shared('auth', 'session') },
      { find: /^@\/lib\/password-rules$/, replacement: shared('auth', 'password-rules') },
      { find: /^@\/lib\/signup-names$/, replacement: shared('auth', 'signup-names') },
      { find: /^@\/lib\/own-path$/, replacement: shared('navigation', 'own-path') },
      { find: /^@\/lib\/money$/, replacement: shared('money', 'money') },
      { find: /^@\/lib\/goal-target$/, replacement: shared('goals', 'goal-target') },
      { find: /^@\/lib\/shift-window-rule$/, replacement: shared('time', 'shift-window') },
      { find: /^@\/lib\/api-schema$/, replacement: shared('api', 'schema') },
      { find: /^@\/lib\/tokens$/, replacement: shared('tokens', 'tokens') },
      // The language is read out of the keychain at module load; in node that
      // would pull React Native's Flow source into a parser that cannot read it.
      {
        find: 'expo-secure-store',
        replacement: path.resolve(import.meta.dirname, 'tests/stubs/secure-store.ts'),
      },
      {
        find: 'expo-crypto',
        replacement: path.resolve(import.meta.dirname, 'tests/stubs/crypto.ts'),
      },
      {
        find: 'expo-notifications',
        replacement: path.resolve(import.meta.dirname, 'tests/stubs/notifications.ts'),
      },
      // Native modules the build is read from; in node there is no build.
      {
        find: /^expo-application$/,
        replacement: path.resolve(import.meta.dirname, 'tests/stubs/application.ts'),
      },
      {
        find: /^expo-constants$/,
        replacement: path.resolve(import.meta.dirname, 'tests/stubs/constants.ts'),
      },
      { find: '@', replacement: path.resolve(import.meta.dirname, 'src') },
    ],
  },
  test: {
    include: ['tests/**/*.spec.ts'],
    environment: 'node',
    globals: true,
    // Somewhere no request can reach: a spec that forgets to stand in for
    // fetch fails here instead of talking to the production site.
    env: { EXPO_PUBLIC_API_BASE: 'https://api.invalid' },
    // Moves the clock ahead when SHIFTER_TEST_DAYS_AHEAD says so, and is
    // otherwise empty. See the file.
    setupFiles: ['tests/setup/clock.ts'],
  },
});
