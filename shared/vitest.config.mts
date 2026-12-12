/*
 * The specs of shared/, run once rather than once per client.
 *
 * Both clients alias these files in, so a copy of each spec in web/tests and
 * another in mobile/tests ran the same code twice and drifted apart in the
 * meantime. The specs here import their subject by a relative path; each
 * client keeps only a smoke test that its own aliases land on these files.
 *
 * Run with the web's vitest (`npm run test:shared` in web/): shared/ has no
 * packages of its own, which is also why this file imports nothing and the
 * specs reach describe, it and expect as globals.
 */
const here = import.meta.dirname;

export default {
  root: here,
  // Vite's cache would otherwise land in shared/node_modules, a folder Metro
  // watches and every source scan walks.
  cacheDir: `${here}/../web/node_modules/.vite-shared`,
  test: {
    fsModuleCachePath: `${here}/../web/node_modules/.vitest-shared`,
    include: ['tests/**/*.spec.ts'],
    environment: 'node',
    globals: true,
    // The web's clock shift, so SHIFTER_TEST_DAYS_AHEAD moves «now» here as
    // it does in both clients. See the file.
    setupFiles: [`${here}/../web/tests/setup/clock.ts`],
  },
};
