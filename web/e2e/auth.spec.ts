import { Page, expect, test } from '@playwright/test';

import { E2eUser, registerUser, someAddress } from './helpers';

/** Signs in through the form, on whatever address the page was opened at. */
async function signIn(page: Page, user: E2eUser): Promise<void> {
  // Attempts to sign in are counted per address, and the whole run, retries
  // included, signs in from this one machine. Each test signs in from an
  // address of its own, which is what separate people look like to the server.
  await page.setExtraHTTPHeaders({ 'X-Forwarded-For': someAddress() });
  await page.locator('input[autocomplete="username"]').fill(user.login);
  await page.locator('input[type="password"]').fill(user.password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

/*
 * No second try for anything in this file. Every way it used to fail was the
 * spec's own doing — a sign-in from the address every other test shares, a
 * navigation raced by the page it was leaving — and a retry hid each of them
 * as a minute lost rather than a failure somebody would read.
 */
test.describe.configure({ retries: 0 });

test('the login form signs a person in and the guard lets them through', async ({ page, context }) => {
  const user = await registerUser();

  await page.goto('/login');
  await signIn(page, user);

  await page.waitForURL('**/dashboard', { timeout: 15_000 });
  await expect(page.locator('[data-day]').first()).toBeVisible();

  // The guard in reverse: a signed-out visitor bounces back to login.
  //
  // The dashboard is closed first. Left open with its session gone, it fails
  // its next request, gives up on refreshing and sends itself to the login
  // form — and that navigation, landing in the middle of this one, used to
  // abort it. A fresh tab in the same browser has the same signed-out storage
  // and nothing running behind it.
  await page.evaluate(() => localStorage.removeItem('shifter.session'));

  const guest = await context.newPage();

  await page.close();
  await guest.goto('/stats');
  await guest.waitForURL('**/login**', { timeout: 15_000 });
});

test('a wrong password answers through the code map, not the raw envelope', async ({ page }) => {
  const user = await registerUser();

  await page.goto('/login');
  await signIn(page, { ...user, password: 'WrongWrong1@' });

  // The dictionary phrase for auth.invalid — not the server's own «Invalid login or password.» fallback.
  await expect(page.getByText('Wrong login or password.')).toBeVisible({ timeout: 10_000 });
});

test('signing in goes back to the page of this site that sent the person to sign in', async ({ page }) => {
  const user = await registerUser();

  await page.goto(`/login?returnUrl=${encodeURIComponent('/stats?p=1')}`);
  await signIn(page, user);

  await page.waitForURL('**/stats?p=1', { timeout: 15_000 });
});

/*
 * One test for each, and so a browser with no session for each: signing out
 * by hand in the middle of a test would leave the page that was open racing
 * the next address to the login form.
 */
const NOT_THIS_SITE = [
  ['a backslash behind the first slash', '/%5Cexample.org'],
  ['two slashes at the start', '//example.org'],
] as const;

for (const [what, returnUrl] of NOT_THIS_SITE) {
  test(`signing in lands on the dashboard when the return address is not a page of this site: ${what}`, async ({ page, baseURL }) => {
    const user = await registerUser();
    const site = new URL(baseURL!).origin;

    // Nothing here is meant to leave the site; were it to try, it gets nowhere.
    await page.route(
      (url) => url.hostname.endsWith('example.org'),
      (route) => route.abort(),
    );

    await page.goto(`/login?returnUrl=${returnUrl}`);
    await signIn(page, user);

    await page.waitForURL('**/dashboard', { timeout: 15_000 });
    expect(new URL(page.url()).origin).toBe(site);
  });
}
