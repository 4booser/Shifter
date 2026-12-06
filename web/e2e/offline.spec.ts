import { BrowserContext, Page, expect, test } from '@playwright/test';

import { E2eUser, registerUser, signIn } from './helpers';

/**
 * The app opened with the network gone, through the real service worker.
 *
 * The worker kept every page by its address with a slash on the end, which
 * the server answers with the landing page, so the cache held six copies of
 * the landing and a page opened offline came up blank, as the landing, or as
 * Next's own «This page couldn’t load» in English. Every other spec blocks the
 * worker or never looks at it; this one is the only place it runs.
 */

const BROKEN = /couldn.t load/i;

let user: E2eUser;

test.beforeAll(async () => {
  user = await registerUser();
});

/** Waits until the worker is in charge of the page, which it takes on its first activation. */
async function controlled(page: Page): Promise<void> {
  await page.evaluate(() => navigator.serviceWorker.ready);
  await page.waitForFunction(() => navigator.serviceWorker.controller !== null);
}

/** A fresh browser, signed in, with one visit to the calendar online and the worker in charge after it. */
async function visitedOnce(context: BrowserContext): Promise<Page> {
  const page = await context.newPage();

  await signIn(page, user);
  await page.goto('/dashboard');
  await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
  await controlled(page);

  // What the calendar fetches by itself once it is up, links to the other
  // pages included, before the network goes.
  await page.waitForLoadState('networkidle');

  return page;
}

/** A page of the app, drawn and saying it is offline, rather than a blank or an error. */
async function opensOffline(page: Page, path: string, title: RegExp): Promise<void> {
  await page.goto(path);

  await expect(page.getByText('offline', { exact: true }).first()).toBeVisible({ timeout: 15_000 });
  await expect(page).toHaveTitle(title);
  await expect(page.getByText(BROKEN)).toHaveCount(0);
}

test.describe('the offline shell', () => {
  test('keeps each page under its own address, and no copy of the landing', async ({ context, request }) => {
    const page = await visitedOnce(context);

    const kept = await page.evaluate(async () => {
      const name = (await caches.keys()).find((key) => key.startsWith('shifter-shell-'));
      const cache = await caches.open(name!);
      const pages: Record<string, string> = {};

      for (const entry of await cache.keys()) {
        const url = new URL(entry.url);

        if (url.pathname.startsWith('/_next/') || url.pathname.startsWith('/icons/')) continue;

        pages[url.pathname + url.search] = await (await cache.match(entry))!.text();
      }

      return pages;
    });

    const landing = await (await request.get('/')).text();

    for (const path of ['/dashboard', '/stats', '/payouts']) {
      expect(kept[path], path).toBe(await (await request.get(path)).text());
    }

    expect(kept['/stats']).not.toBe(kept['/payouts']);

    for (const [path, body] of Object.entries(kept)) {
      expect(path, 'kept by an address the server answers with the landing').not.toMatch(/.\/$/);
      expect(body === landing, `${path} holds the landing page`).toBe(false);
    }
  });

  test('opens the app’s pages and the «Start a shift» shortcut after one visit online', async ({ context }) => {
    const page = await visitedOnce(context);

    await context.setOffline(true);

    await opensOffline(page, '/payouts', /Payouts/);
    await opensOffline(page, '/stats', /Statistics/);
    await opensOffline(page, '/schedule', /Schedule/);
    await opensOffline(page, '/gigs', /Gigs/);
    await opensOffline(page, '/report', /report/i);
    await opensOffline(page, '/dashboard?action=start', /Calendar/);
    await expect(page.locator('[data-day]').first()).toBeVisible();
  });

  test('opens cold without a network, and a tab moves to another page', async ({ context }) => {
    const first = await visitedOnce(context);

    await first.close();
    await context.setOffline(true);

    const page = await context.newPage();

    await opensOffline(page, '/dashboard', /Calendar/);

    await page.locator('a[href="/payouts"]').first().click();
    await expect(page).toHaveURL(/\/payouts$/);
    await expect(page).toHaveTitle(/Payouts/);
    await expect(page.getByText(BROKEN)).toHaveCount(0);
  });

  test('reloads the calendar offline on the very first visit', async ({ context }) => {
    const page = await context.newPage();

    await signIn(page, user);
    await page.goto('/dashboard');
    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await controlled(page);

    // The page was drawn before the worker was there, so none of its files
    // went through it; what the install kept is all there is.
    await context.setOffline(true);
    await page.reload();

    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('offline', { exact: true }).first()).toBeVisible();
    await expect(page.getByText(BROKEN)).toHaveCount(0);
  });

  test('says there is no network, in words, where nothing was kept', async ({ browser }) => {
    // A browser that has never been here, so the worker has nothing yet.
    const context = await browser.newContext({ locale: 'uk-UA' });
    const page = await context.newPage();

    await page.goto('/login');
    await controlled(page);

    // Everything the worker kept, gone; the worker itself stays.
    await page.evaluate(async () => {
      for (const key of await caches.keys()) await caches.delete(key);
    });

    // A page this browser never fetched, so not even its own cache has it.
    await context.setOffline(true);
    await page.goto('/compare');

    await expect(page.getByRole('heading', { name: 'Немає мережі' })).toBeVisible();
    await expect(page.getByText(BROKEN)).toHaveCount(0);

    await context.close();
  });
});
