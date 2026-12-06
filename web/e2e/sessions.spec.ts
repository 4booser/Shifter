import { Browser, BrowserContext, Page, Request, expect, test } from '@playwright/test';

import { E2eUser, apiGet, apiPut, createShiftTemplate, registerUser, someAddress, todayKey } from './helpers';

/*
 * A session across tabs, sign-outs and a browser that changes hands. Each
 * spec is about what is left: a session still there after two tabs renewed it
 * at once or a renewal that could not be made just then, nothing of the last
 * person in the browser after they signed out, and none of their unsent days
 * going out under the next one.
 */

const BASE = process.env['E2E_BASE'] ?? 'http://localhost:5208';
const API = `${BASE}/shifter/v1`;

interface Pair {
  access_token: string;
  refresh_token: string;
  expires_at: string;
}

/** Another sign-in for the same account: another device. */
async function anotherDevice(user: E2eUser): Promise<Pair> {
  const response = await fetch(`${API}/auth/user/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', 'X-Forwarded-For': someAddress() },
    body: JSON.stringify({ login: user.login, password: user.password }),
  });

  expect(response.ok).toBe(true);

  return (await response.json()) as Pair;
}

/** Stores a session once, as signing in leaves it, so that signing out can take it away again. */
async function plant(page: Page, session: unknown): Promise<void> {
  await page.goto('/login');
  await page.evaluate((stored) => {
    localStorage.setItem('shifter.session', JSON.stringify(stored));
    localStorage.setItem('shifter.tour.v1', 'seen');
  }, session);
}

/** The same session with an access token the server no longer takes, as it is a quarter of an hour on: still its own account's, its signature no good. */
const ranOut = (session: unknown): Pair => {
  const [header, payload] = (session as Pair).access_token.split('.');

  return { ...(session as Pair), access_token: `${header}.${payload}.no-longer-good` };
};

async function onDashboard(page: Page): Promise<void> {
  await expect(page).toHaveURL(/\/dashboard/);
  await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
}

async function signOutFromMenu(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Account' }).click();
  await page.getByRole('button', { name: 'Sign out' }).click();
}

const pause = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * A browser of its own, arriving from an address of its own. Three tabs
 * loading the calendar at once ask the server for a good deal, and from the
 * one address every spec shares that would run into the general limit, whose
 * pause the renewal then honours by asking again later.
 */
async function freshContext(browser: Browser): Promise<BrowserContext> {
  return browser.newContext({ baseURL: BASE, extraHTTPHeaders: { 'X-Forwarded-For': someAddress() } });
}

test.describe('tabs whose access token ran out', () => {
  for (const offset of [0, 30, 150, 300]) {
    test(`renew once and all stay signed in, ${offset} ms apart, with a slow renewal`, async ({ browser }) => {
      const user = await registerUser();
      const laptop = await anotherDevice(user);
      const context = await freshContext(browser);
      let renewals = 0;

      await context.route('**/shifter/v1/auth/refresh', async (route) => {
        renewals += 1;
        await pause(300);
        await route.continue();
      });

      const one = await context.newPage();

      await plant(one, ranOut(user.session));

      const two = await context.newPage();
      const three = await context.newPage();

      await Promise.all([
        one.goto('/dashboard'),
        pause(offset).then(() => two.goto('/dashboard')),
        pause(offset * 2).then(() => three.goto('/dashboard')),
      ]);

      for (const page of [one, two, three]) await onDashboard(page);

      expect(renewals).toBe(1);

      // Nothing was taken for a theft: the account's other device renews.
      const other = await fetch(`${API}/auth/refresh`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ refresh_token: laptop.refresh_token }),
      });

      expect(other.status).toBe(200);

      await context.close();
    });
  }
});

test('a renewal the server cannot make just now keeps the session and the day typed into it', async ({ browser }) => {
  const user = await registerUser();
  const context = await freshContext(browser);
  const page = await context.newPage();
  const today = todayKey();

  await plant(page, user.session);
  await page.goto('/dashboard');
  await onDashboard(page);
  await page.locator(`[data-day="${today}"]`).click();

  // The token runs out while the day is open, and the first renewal finds
  // the server not taking requests.
  let refused = false;

  await context.route('**/shifter/v1/auth/refresh', async (route) => {
    if (refused) return route.continue();

    refused = true;

    return route.fulfill({ status: 503, headers: { 'Retry-After': '1' }, body: '' });
  });
  await page.evaluate((stale) => localStorage.setItem('shifter.session', JSON.stringify(stale)), ranOut(user.session));

  const note = page.getByRole('textbox', { name: 'Note' });

  await note.fill('typed through a bad moment');
  await note.blur();

  await expect.poll(() => refused).toBe(true);
  await expect(page).toHaveURL(/\/dashboard/);

  // Held, then sent once the pause is over.
  await expect
    .poll(
      async () => {
        const days = (await apiGet(user.token, `/days?from=${today}&to=${today}`)) as { days: { note: string | null }[] };

        return days.days[0]?.note ?? null;
      },
      { timeout: 20_000 },
    )
    .toBe('typed through a bad moment');

  expect(await page.evaluate(() => localStorage.getItem('shifter.session'))).not.toBeNull();

  await context.close();
});

test('signing out leaves nothing of the person for the next one', async ({ browser }) => {
  const first = await registerUser();
  const context = await freshContext(browser);
  const page = await context.newPage();
  const today = todayKey();

  await createShiftTemplate(first.token);
  await plant(page, first.session);
  await page.goto('/dashboard');
  await onDashboard(page);

  // Their shift today.
  await page.getByRole('button', { name: /Bar/ }).first().click();
  await page.locator(`[data-day="${today}"]`).click();
  await expect(page.locator(`[data-day="${today}"]`).getByText('Bar')).toBeVisible({ timeout: 10_000 });
  await expect
    .poll(async () => {
      const days = (await apiGet(first.token, `/days?from=${today}&to=${today}`)) as { days: { shifts: unknown[] }[] };

      return days.days[0]?.shifts.length ?? 0;
    })
    .toBe(1);

  // Once the worker is in charge, the calendar it answers offline is theirs.
  await page.evaluate(async () => {
    await navigator.serviceWorker.ready;
  });
  await page.reload();
  await onDashboard(page);
  await expect(page.locator(`[data-day="${today}"]`).getByText('Bar')).toBeVisible({ timeout: 10_000 });

  const cachedApi = () =>
    page.evaluate(async () => {
      const cached: string[] = [];

      for (const name of await caches.keys()) {
        for (const request of await (await caches.open(name)).keys()) cached.push(new URL(request.url).pathname + new URL(request.url).search);
      }

      return cached.filter((path) => path.startsWith('/shifter/v1/'));
    });

  await expect.poll(async () => (await cachedApi()).length).toBeGreaterThan(0);

  // Their statistics too, whose year of days the offline copy would otherwise give the next person there.
  const beforeStats = (await cachedApi()).length;

  await page.goto('/stats');
  await expect.poll(async () => (await cachedApi()).length).toBeGreaterThan(beforeStats);

  await page.evaluate(() => {
    localStorage.setItem('shifter.mono.token', 'their-personal-token');
    localStorage.setItem('shifter.mono.cache', '{}');
    localStorage.setItem('shifter.bank.lock', 'on');
    localStorage.setItem('shifter.achievements', '[]');
  });

  await signOutFromMenu(page);
  await expect(page).toHaveURL(/\/login/);

  const keys = await page.evaluate(() => Object.keys(localStorage));

  expect(keys.filter((key) => /^shifter\.(mono|bank)\.|^shifter\.(liveShift|achievements|session)$/.test(key))).toEqual([]);
  expect(await cachedApi()).toEqual([]);

  // The next person signs in on the same browser, and the network goes.
  const second = await registerUser();

  await page.evaluate((stored) => localStorage.setItem('shifter.session', JSON.stringify(stored)), second.session);
  await page.goto('/dashboard');
  await onDashboard(page);
  await context.setOffline(true);
  await page.reload().catch(() => undefined);
  await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
  await pause(1_500);

  await expect(page.locator(`[data-day="${today}"]`).getByText('Bar')).toHaveCount(0);

  // Nor are the statistics theirs.
  await page.goto('/stats').catch(() => undefined);
  await pause(1_500);
  await expect(page.getByText('Bar', { exact: true })).toHaveCount(0);

  // And the bank asks them to connect their own.
  expect(await page.evaluate(() => localStorage.getItem('shifter.mono.token'))).toBeNull();

  await context.close();
});

test.describe('a day saved offline by one account', () => {
  for (const theirs of [false, true]) {
    test(`does not go out under the next account${theirs ? ', which has a day of its own on that date' : ''}`, async ({ browser }) => {
      const first = await registerUser();
      const second = await registerUser();
      const today = todayKey();
      const context = await freshContext(browser);
      const page = await context.newPage();
      const writes: { auth: string | undefined; path: string }[] = [];

      if (theirs) {
        await apiPut(second.token, `/days/${today}`, {
          shifts: [],
          sales: [],
          tips: 10,
          tips_cash: null,
          tip_pool: null,
          deductions: null,
          deduction_reason: null,
          note: 'their own note',
          colour: null,
          version: 0,
        });
      }

      page.on('request', (request: Request) => {
        if (request.method() === 'PUT' && request.url().includes('/shifter/v1/days/')) {
          writes.push({ auth: request.headers()['authorization'], path: new URL(request.url()).pathname });
        }
      });

      await plant(page, first.session);
      await page.goto('/dashboard');
      await onDashboard(page);
      await page.locator(`[data-day="${today}"]`).click();

      await context.setOffline(true);

      const note = page.getByRole('textbox', { name: 'Note' });

      await note.fill('written in the cellar');
      await note.blur();

      await expect(page.getByTitle('days waiting to sync')).toBeVisible();

      // The session ends without its owner signing out, and somebody else
      // signs in on the same browser: the day stays, as its owner's. The
      // session changes before the network is back, so the owner's own tab
      // has no moment to send it under the owner.
      await page.evaluate((stored) => localStorage.setItem('shifter.session', JSON.stringify(stored)), second.session);
      await context.setOffline(false);
      await page.goto('/dashboard');
      await onDashboard(page);
      await pause(2_000);

      expect(writes.filter((write) => write.auth === `Bearer ${second.token}`)).toEqual([]);
      await expect(page.getByTitle('days waiting to sync')).toHaveCount(0);
      await expect(page.getByText('written in the cellar')).toHaveCount(0);

      const theirDay = (await apiGet(second.token, `/days?from=${today}&to=${today}`)) as { days: { note: string | null }[] };

      expect(theirDay.days[0]?.note ?? null).toBe(theirs ? 'their own note' : null);

      // Its owner comes back, and it goes.
      await page.evaluate((stored) => localStorage.setItem('shifter.session', JSON.stringify(stored)), first.session);
      await page.goto('/dashboard');
      await onDashboard(page);

      await expect
        .poll(
          async () => {
            const days = (await apiGet(first.token, `/days?from=${today}&to=${today}`)) as { days: { note: string | null }[] };

            return days.days[0]?.note ?? null;
          },
          { timeout: 15_000 },
        )
        .toBe('written in the cellar');

      await context.close();
    });
  }
});

test('signing out with a day still waiting asks, and without it takes the day off the browser', async ({ browser }) => {
  const user = await registerUser();
  const today = todayKey();
  const context = await freshContext(browser);
  const page = await context.newPage();

  await plant(page, user.session);
  await page.goto('/dashboard');
  await onDashboard(page);
  await page.locator(`[data-day="${today}"]`).click();
  await context.setOffline(true);

  const note = page.getByRole('textbox', { name: 'Note' });

  await note.fill('written in the cellar');
  await note.blur();
  await expect(page.getByTitle('days waiting to sync')).toBeVisible();

  await signOutFromMenu(page);
  await expect(page.getByRole('dialog')).toContainText('Signing out without them removes them from this device');

  // Nothing can go without a network: the question stays, and so does the person.
  await page.getByRole('button', { name: 'Send and sign out' }).click();
  await expect(page.getByRole('dialog')).toContainText('Not all of them went');
  await expect(page).toHaveURL(/\/dashboard/);

  await page.getByRole('button', { name: 'Sign out without them' }).click();
  await expect(page).toHaveURL(/\/login/);
  await context.setOffline(false);

  // Back again: nothing waits, and nothing of it reached the server.
  await page.evaluate((stored) => localStorage.setItem('shifter.session', JSON.stringify(stored)), user.session);
  await page.goto('/dashboard');
  await onDashboard(page);
  await pause(2_000);

  await expect(page.getByTitle('days waiting to sync')).toHaveCount(0);

  const days = (await apiGet(user.token, `/days?from=${today}&to=${today}`)) as { days: { note: string | null }[] };

  expect(days.days[0]?.note ?? null).toBeNull();

  await context.close();
});

test('a day the build before kept offline goes out once the new one loads', async ({ browser }) => {
  const user = await registerUser();
  const today = todayKey();
  const context = await freshContext(browser);
  const page = await context.newPage();

  await plant(page, user.session);

  // As the build before left it: its own database, one day per date, no owner.
  await page.evaluate(
    (date) =>
      new Promise<void>((resolve, reject) => {
        const request = indexedDB.open('shifter-offline', 1);

        request.onupgradeneeded = () => request.result.createObjectStore('days', { keyPath: 'date' });
        request.onerror = () => reject(request.error);
        request.onsuccess = () => {
          const put = request.result.transaction('days', 'readwrite').objectStore('days').put({
            date,
            queuedAt: Date.now(),
            body: {
              shifts: [],
              sales: [],
              tips: null,
              tips_cash: null,
              tip_pool: null,
              deductions: null,
              deduction_reason: null,
              note: 'kept by the build before',
              colour: null,
              version: 0,
            },
          });

          put.onsuccess = () => {
            request.result.close();
            resolve();
          };
          put.onerror = () => reject(put.error);
        };
      }),
    today,
  );

  await page.goto('/dashboard');
  await onDashboard(page);

  await expect
    .poll(
      async () => {
        const days = (await apiGet(user.token, `/days?from=${today}&to=${today}`)) as { days: { note: string | null }[] };

        return days.days[0]?.note ?? null;
      },
      { timeout: 15_000 },
    )
    .toBe('kept by the build before');

  await context.close();
});
