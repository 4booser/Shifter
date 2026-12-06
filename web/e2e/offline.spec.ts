import { BrowserContext, Page, expect, test } from '@playwright/test';

import { E2eUser, apiGet, apiPut, createShiftTemplate, registerUser, signIn, todayKey } from './helpers';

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

/*
 * The days themselves, not the shell: a day changed with the network gone is
 * kept in the browser (lib/store/offline.ts, IndexedDB), counted in the
 * header, survives the page being reloaded, and goes to the server once when
 * the network comes back. The unit tests run that queue against a stand-in
 * for IndexedDB; this is the one place it runs in a browser.
 */
test.describe('the days kept while offline', () => {
  test('a day changed offline survives a reload and is saved once when the network returns', async ({ context }) => {
    const owner = await registerUser();
    const shift = await createShiftTemplate(owner.token, { autoClock: false });
    const today = todayKey();

    // Today's shift planned beforehand, as it would be: offline is where it
    // gets marked as worked.
    await apiPut(owner.token, `/days/${today}`, {
      shifts: [
        {
          shift_id: shift,
          worked: false,
          needs_cover: false,
          actual_start: null,
          actual_end: null,
          break_minutes: null,
          revenue: null,
        },
      ],
      sales: [],
      tips: null,
      tips_cash: null,
      deductions: 0,
      deduction_reason: null,
      note: null,
    });

    const day = async () => {
      const read = (await apiGet(owner.token, `/days?from=${today}&to=${today}`)) as {
        days: { shifts: { worked: boolean }[]; tips: number | null; note: string | null }[];
      };
      const found = read.days[0];

      return {
        shifts: found?.shifts.length ?? 0,
        worked: found?.shifts.every((one) => one.worked) ?? false,
        tips: found?.tips ?? null,
        note: found?.note ?? null,
      };
    };

    const saved = { shifts: 1, worked: true, tips: 350, note: 'written in the cellar' };
    const page = await context.newPage();

    await signIn(page, owner);
    await page.goto('/dashboard');
    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await controlled(page);
    await page.waitForLoadState('networkidle');

    // Today's panel open, then the network gone: the shift marked as worked,
    // the tips and a note go in with nothing to send them to.
    await page.locator(`[data-day="${today}"]`).click();

    const panel = page.getByTestId('day-panel');

    await expect(panel).toBeVisible();
    await context.setOffline(true);

    await panel.getByRole('button', { name: 'Planned' }).click();
    await panel.getByRole('spinbutton', { name: 'Tips' }).fill('350');

    const note = panel.getByRole('textbox', { name: 'Note' });

    await note.fill('written in the cellar');
    await note.blur();

    await expect(page.getByTitle('days waiting to sync')).toBeVisible();
    await expect(panel.getByRole('status')).toHaveText(/sent when the network returns/);

    // The panel saves a moment after each change, so the first copy can be
    // queued before the tips and the note are in it. Reloading before the
    // last one is held would test a smaller day than the one typed.
    await expect
      .poll(() =>
        page.evaluate(
          (date) =>
            new Promise<unknown>((resolve) => {
              const opened = indexedDB.open('shifter-offline-2');

              opened.onsuccess = () => {
                const all = opened.result.transaction('held').objectStore('held').getAll();

                all.onsuccess = () => {
                  const held = (all.result as { date: string; body: { tips: unknown; note: unknown } }[]).find(
                    (entry) => entry.date === date,
                  );

                  opened.result.close();
                  resolve(held === undefined ? null : { tips: held.body.tips, note: held.body.note });
                };
              };
              opened.onerror = () => resolve(null);
            }),
          today,
        ),
      )
      .toEqual({ tips: 350, note: 'written in the cellar' });

    // Reloaded with no network: the worker draws the page, the browser still
    // holds the day, and the header still counts it.
    await page.reload();
    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await expect(page.getByTitle('days waiting to sync')).toBeVisible({ timeout: 10_000 });
    expect(await day()).toEqual({ shifts: 1, worked: false, tips: null, note: null });

    await context.setOffline(false);

    await expect.poll(day, { timeout: 15_000 }).toEqual(saved);
    await expect(page.getByTitle('days waiting to sync')).toHaveCount(0, { timeout: 10_000 });

    // Sent once: nothing left to send again on the next load, and the shift
    // still the one it was rather than a second beside it.
    await page.reload();
    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await page.waitForLoadState('networkidle');
    await expect(page.getByTitle('days waiting to sync')).toHaveCount(0);
    expect(await day()).toEqual(saved);
  });
});

test.describe('the brush without a network', () => {
  /** What the server has on a date, by template id. */
  async function onServer(token: string, date: string): Promise<number[]> {
    const read = (await apiGet(token, `/days?from=${date}&to=${date}`)) as { days: { date: string; shifts: { shift_id: number }[] }[] };

    return read.days.find((day) => day.date === date)?.shifts.map((shift) => shift.shift_id) ?? [];
  }

  test('puts the day in the queue, keeps the calendar on screen, and sends it once the network is back', async ({ context }) => {
    const owner = await registerUser();
    const template = await createShiftTemplate(owner.token, { autoClock: false });
    const page = await context.newPage();
    const today = page.locator(`[data-day="${todayKey()}"]`);
    const waiting = page.getByTitle('days waiting to sync');

    await signIn(page, owner);
    await page.goto('/dashboard');
    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await expect(page.getByTestId('summary-earned')).toHaveText(/^\D*0\D*$/, { timeout: 15_000 });
    await page.waitForLoadState('networkidle');

    // The brush armed while the network is still there, then the network goes.
    await page.getByRole('button', { name: /Bar/ }).first().click();
    await expect(page.getByText('Placing', { exact: false })).toBeVisible();
    await context.setOffline(true);

    await today.click();

    // On the page and in the queue, and the calendar still the calendar: the
    // reads after the stroke could not be made, and nothing says the data is gone.
    await expect(today.getByText('Bar')).toBeVisible({ timeout: 10_000 });
    await expect(waiting).toHaveText('1', { timeout: 10_000 });
    await expect(page.getByText('offline', { exact: true }).first()).toBeVisible();
    await expect(page.getByText(/Could not load your data/)).toHaveCount(0);
    await expect(page.getByText(BROKEN)).toHaveCount(0);
    await expect(page.locator('[data-day]').first()).toBeVisible();
    expect(await onServer(owner.token, todayKey())).toEqual([]);

    await context.setOffline(false);

    await expect.poll(() => onServer(owner.token, todayKey()), { timeout: 15_000 }).toEqual([template]);
    await expect(waiting).toHaveCount(0, { timeout: 10_000 });
    await expect(page.getByTestId('summary-earned')).toHaveText(/^\D*800\D*$/, { timeout: 10_000 });
    await expect(today.getByText('Bar')).toBeVisible();
  });
});
