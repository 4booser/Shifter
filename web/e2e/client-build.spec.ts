import { expect, test } from '@playwright/test';

import { createShiftTemplate, openDashboard, registerUser, signIn } from './helpers';

/**
 * The site as built says which build it is: in the header on every request to
 * the server, and in a crash report. The bundle carries the commit it was built
 * from; the deploy gate builds with GITHUB_SHA, and a run by hand names its
 * build in E2E_BUILD. Without either, only the shape is checked.
 */

test.use({ serviceWorkers: 'block' });

const commit = process.env['E2E_BUILD'] ?? process.env['GITHUB_SHA'];
// Cut the way the site cuts it: a full commit hash to git's short form, anything else as it is.
const build =
  commit === undefined || commit === '' ? null : /^[0-9a-f]{40}$/i.test(commit) ? commit.slice(0, 7).toLowerCase() : commit;
const client = build === null ? /^web\/[A-Za-z0-9._+-]+$/ : `web/${build}`;

test('every request to the server names the build of the site that sent it', async ({ page }) => {
  const user = await registerUser();

  await createShiftTemplate(user.token);
  await signIn(page, user);

  const seen: { url: string; client: string | undefined }[] = [];

  page.on('request', (request) => {
    if (new URL(request.url()).pathname.startsWith('/shifter/v1/')) {
      seen.push({ url: request.url(), client: request.headers()['x-shifter-client'] });
    }
  });

  await openDashboard(page);
  await page.waitForLoadState('networkidle');

  expect(seen.length).toBeGreaterThan(3);

  for (const request of seen) expect(request.client, request.url).toMatch(client);
});

test('a crash report names the build it came from', async ({ page }) => {
  const user = await registerUser();

  await signIn(page, user);
  // Something breaking once the page is up, the way a fault in the bundle would.
  await page.addInitScript(() =>
    addEventListener('load', () =>
      setTimeout(() => {
        throw new Error('e2e probe');
      }, 0),
    ),
  );

  const report = page.waitForRequest(
    (request) => request.method() === 'POST' && new URL(request.url()).pathname === '/shifter/v1/status/client-error',
    { timeout: 15_000 },
  );

  await openDashboard(page);

  const sent = await report;
  const body = sent.postDataJSON() as { build: string; message: string };

  expect(body.message).toContain('e2e probe');
  expect(body.build).not.toBe('');

  if (build !== null) expect(body.build).toBe(build);

  expect(sent.headers()['x-shifter-client']).toMatch(client);
});
