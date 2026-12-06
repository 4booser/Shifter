import { Page, expect, test } from '@playwright/test';

import { E2eUser, apiPost, apiPut, createShiftTemplate, registerUser, signIn } from './helpers';

/*
 * What a page shows while its data is on the way, when it could not be read,
 * and how many times it asks. An account with records must never be offered
 * the first-run wizard, a period that could not be read must not read as
 * zero, a slow answer for an old period must not land on a new one, and a
 * page that breaks keeps the frame around it.
 */

const WIZARD = 'Sixty seconds and it starts counting';

// The service worker answers some reads itself, out of reach of page.route.
test.use({ serviceWorkers: 'block' });

/** The server's own shape for a crash, as GlobalExceptionMiddleware writes it. */
const CRASH = { status: 500, error: 'Internal Server Error', code: null, message: 'Internal server error.' };

const isApi = (url: string) => new URL(url).pathname.startsWith('/shifter/v1/');

/** Somebody who has a place, a shift and worked days in this month: an account that is not new. */
async function worker(): Promise<{ user: E2eUser; shift: number }> {
  const user = await registerUser();
  const shift = await createShiftTemplate(user.token, { autoClock: false });

  await apiPost(user.token, '/locations', {
    name: 'Bar',
    address: null,
    colour: '#4f46e5',
    pay_period: 'monthly',
    pay_day: 10,
    pay_anchor: null,
    overtime_weekly_hours: 40,
    overtime_multiplier: 1.5,
    night_multiplier: 1.3,
    night_from: '22:00',
    night_to: '06:00',
    public_holiday_multiplier: 1,
    holiday_country: 'UA',
    tip_out_of_tips_percent: 0,
    tip_out_of_sales_percent: 0,
    meal_deduction: 0,
    tax_percent: 0,
    tax_tips: false,
    holiday_percent: 0,
    currency: null,
  });

  return { user, shift };
}

/** A worked day: eight hours at 100 and 350 in tips, 1 150 in all. */
async function worked(user: E2eUser, shift: number, date: string): Promise<void> {
  await apiPut(user.token, `/days/${date}`, {
    shifts: [
      { shift_id: shift, worked: true, needs_cover: false, actual_start: null, actual_end: null, break_minutes: null, revenue: null },
    ],
    sales: [],
    tips: 350,
    tips_cash: null,
    deductions: 0,
    deduction_reason: null,
    note: null,
  });
}

const key = (date: Date) =>
  `${date.getFullYear()}-${`${date.getMonth() + 1}`.padStart(2, '0')}-${`${date.getDate()}`.padStart(2, '0')}`;

/** Watches the page for the wizard from before its first script runs, so a flash of it is caught too. */
async function watchForWizard(page: Page): Promise<void> {
  await page.addInitScript((phrase) => {
    (window as unknown as { __wizard: boolean }).__wizard = false;
    new MutationObserver(() => {
      if (document.body?.innerText.includes(phrase)) (window as unknown as { __wizard: boolean }).__wizard = true;
    }).observe(document, { subtree: true, childList: true, characterData: true });
  }, WIZARD);
}

const wizardSeen = (page: Page) => page.evaluate(() => (window as unknown as { __wizard: boolean }).__wizard);

test.describe('the calendar while its lists are on the way', () => {
  test('never offers the wizard to an account whose places come late', async ({ page }) => {
    const { user } = await worker();

    await signIn(page, user);
    await watchForWizard(page);
    await page.route('**/shifter/v1/locations*', async (route) => {
      await new Promise((resolve) => setTimeout(resolve, 2_000));
      await route.continue();
    });

    await page.goto('/dashboard');
    await expect(page.locator('[data-tour="tiles"]')).toBeVisible({ timeout: 15_000 });

    expect(await wizardSeen(page)).toBe(false);
  });

  test('says the places could not be read, instead of offering a fresh start', async ({ page }) => {
    const { user } = await worker();

    await signIn(page, user);
    await watchForWizard(page);
    await page.route('**/shifter/v1/locations*', (route) =>
      route.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ ...CRASH, status: 503, message: 'Service Unavailable' }) }),
    );

    await page.goto('/dashboard');

    await expect(page.getByTestId('load-failed')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByRole('button', { name: 'Try again' })).toBeVisible();
    expect(await wizardSeen(page)).toBe(false);
    // Neither the proxy's words nor the server's address.
    await expect(page.getByText('Service Unavailable')).toHaveCount(0);
  });

  test('still offers the wizard to somebody who has no place yet', async ({ page }) => {
    const user = await registerUser();

    await signIn(page, user);
    await page.goto('/dashboard');

    await expect(page.getByText(WIZARD)).toBeVisible({ timeout: 15_000 });
  });
});

test.describe('a server that answers every read with a crash', () => {
  test('the calendar shows no wizard and no zeros, and "Try again" brings the data once it is back', async ({ page }) => {
    const { user, shift } = await worker();

    await worked(user, shift, key(new Date()));
    await signIn(page, user);
    await watchForWizard(page);

    const crash = (route: import('@playwright/test').Route) =>
      route.request().method() === 'GET' && isApi(route.request().url())
        ? route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify(CRASH) })
        : route.continue();

    await page.route('**/shifter/v1/**', crash);
    await page.goto('/dashboard');

    await expect(page.getByTestId('load-failed')).toBeVisible({ timeout: 15_000 });
    expect(await wizardSeen(page)).toBe(false);
    await expect(page.locator('[data-tour="tiles"]')).toHaveCount(0);
    await expect(page.getByText('Internal server error.')).toHaveCount(0);

    await page.unroute('**/shifter/v1/**', crash);
    await page.getByRole('button', { name: 'Try again' }).click();

    await expect(page.locator('[data-tour="tiles"]')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByTestId('load-failed')).toHaveCount(0);
  });

  test('statistics shows no zeros and no "nothing earned", and "Try again" brings the figures', async ({ page }) => {
    const { user, shift } = await worker();

    await worked(user, shift, key(new Date()));
    await signIn(page, user);

    const crash = (route: import('@playwright/test').Route) =>
      route.request().method() === 'GET' && isApi(route.request().url())
        ? route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify(CRASH) })
        : route.continue();

    await page.route('**/shifter/v1/**', crash);
    await page.goto('/stats');

    await expect(page.getByTestId('load-failed')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('Nothing earned in this stretch yet.')).toHaveCount(0);
    await expect(page.locator('.tile--hero')).toHaveCount(0);

    await page.unroute('**/shifter/v1/**', crash);
    await page.getByRole('button', { name: 'Try again' }).click();

    await expect(page.locator('.tile--hero')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByTestId('load-failed')).toHaveCount(0);
  });

  test('statistics shows its shape, not zeros, while the period is on the way', async ({ page }) => {
    const { user } = await worker();

    await signIn(page, user);
    await page.route('**/shifter/v1/days?*base=*', async (route) => {
      await new Promise((resolve) => setTimeout(resolve, 2_500));
      await route.continue();
    });

    await page.goto('/stats');

    await expect(page.getByTestId('stats-loading')).toBeVisible({ timeout: 15_000 });
    await expect(page.locator('.tile--hero')).toHaveCount(0);
    await expect(page.getByText('Nothing earned in this stretch yet.')).toHaveCount(0);
    await expect(page.locator('.tile--hero')).toBeVisible({ timeout: 15_000 });
  });
});

test.describe('statistics switched quickly between periods', () => {
  test('shows the month picked last, and cancels the slow read of all time', async ({ page }) => {
    const { user, shift } = await worker();
    const today = new Date();

    // One worked day this month, and ten three months back that only "all time" sees.
    await worked(user, shift, key(today));

    for (let day = 1; day <= 10; day += 1) {
      await worked(user, shift, key(new Date(today.getFullYear(), today.getMonth() - 3, day)));
    }

    await signIn(page, user);
    await page.goto('/stats');

    const earned = page.locator('.tile--hero .tile-value');
    const digits = async () => (await earned.innerText()).replace(/\D/g, '');

    await expect.poll(digits, { timeout: 15_000 }).toMatch(/^1150(00)?$/);

    const cancelled: string[] = [];

    page.on('requestfailed', (request) => {
      if (request.url().includes('from=2000-01-01')) cancelled.push(request.url());
    });

    // "All time" answers late; "This month" is picked before it does.
    await page.route('**/shifter/v1/days?from=2000-01-01*', async (route) => {
      await new Promise((resolve) => setTimeout(resolve, 2_500));
      await route.continue().catch(() => undefined);
    });

    await page.getByRole('radio', { name: 'All time' }).or(page.getByRole('button', { name: 'All time' })).first().click();
    await page.waitForTimeout(150);
    await page.getByRole('radio', { name: 'This month' }).or(page.getByRole('button', { name: 'This month' })).first().click();

    // Well past the moment the slow answer would have landed.
    await page.waitForTimeout(3_500);

    expect(await digits()).toMatch(/^1150(00)?$/);
    expect(cancelled.length).toBeGreaterThan(0);
    await expect(page.getByRole('alert').filter({ hasText: /\S/ })).toHaveCount(0);
  });

  test('typed dates show the range typed last', async ({ page }) => {
    const { user, shift } = await worker();
    const today = new Date();
    const first = new Date(today.getFullYear(), today.getMonth() - 3, 1);

    for (let day = 1; day <= 10; day += 1) {
      await worked(user, shift, key(new Date(first.getFullYear(), first.getMonth(), day)));
    }

    await signIn(page, user);
    await page.goto('/stats');
    await expect(page.locator('.tile--hero')).toBeVisible({ timeout: 15_000 });

    // Every range but the last answers late.
    await page.route('**/shifter/v1/days?*base=*', async (route) => {
      const url = new URL(route.request().url());
      const last = url.searchParams.get('to') === key(new Date(first.getFullYear(), first.getMonth(), 2));

      if (!last) await new Promise((resolve) => setTimeout(resolve, 2_000));

      await route.continue().catch(() => undefined);
    });

    const from = page.getByLabel('From');
    const to = page.getByLabel('To');

    await from.fill(key(first));
    await to.fill(key(new Date(first.getFullYear(), first.getMonth(), 10)));
    await to.fill(key(new Date(first.getFullYear(), first.getMonth(), 2)));

    await page.waitForTimeout(3_000);

    // Two days of 1 150.
    await expect.poll(async () => (await page.locator('.tile--hero .tile-value').innerText()).replace(/\D/g, '')).toMatch(/^2300(00)?$/);
  });
});

test.describe('requests', () => {
  test('the calendar asks for nothing twice when it opens', async ({ page }) => {
    const { user, shift } = await worker();

    await worked(user, shift, key(new Date()));
    await signIn(page, user);

    const asked: string[] = [];

    page.on('request', (request) => {
      if (isApi(request.url())) asked.push(`${request.method()} ${new URL(request.url()).pathname}${new URL(request.url()).search}`);
    });

    await page.goto('/dashboard');
    await expect(page.locator('[data-tour="tiles"]')).toBeVisible({ timeout: 15_000 });
    // The badge check waits a couple of seconds; it is one of the reads too.
    await page.waitForTimeout(4_000);

    const reads = asked.filter((line) => line.startsWith('GET '));
    const twice = reads.filter((line, index) => reads.indexOf(line) !== index);

    expect(twice).toEqual([]);
    expect(reads.length).toBeLessThanOrEqual(20);
  });

  test('the day page under the calendar does not wait for the paragraph, and asks for the brief twice at most', async ({ page }) => {
    const { user, shift } = await worker();

    await worked(user, shift, key(new Date()));
    await signIn(page, user);

    const asked: string[] = [];

    page.on('request', (request) => {
      if (isApi(request.url())) asked.push(`${request.method()} ${new URL(request.url()).pathname}`);
    });

    // The paragraph is held back, as a slow model once held it.
    let release = () => {};
    const held = new Promise<void>((resolve) => (release = resolve));

    await page.route('**/shifter/v1/brief/today*', async (route) => {
      await held;
      await route.continue();
    });

    await page.goto('/dashboard');

    // The blocks are drawn while the paragraph is still on its way.
    await expect(page.getByText('The whole month, charted')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('daily summary')).toHaveCount(0);

    release();

    await expect(page.getByText('daily summary')).toBeVisible({ timeout: 15_000 });

    // The paragraph, and the blocks with the chart's facts beside them.
    expect(asked.filter((line) => line.startsWith('GET /shifter/v1/brief/')).sort()).toEqual([
      'GET /shifter/v1/brief/blocks',
      'GET /shifter/v1/brief/today',
    ]);
  });

  test('the badges are counted at most once a day', async ({ page }) => {
    const { user } = await worker();

    await signIn(page, user);

    let sweeps = 0;

    page.on('request', (request) => {
      if (new URL(request.url()).pathname === '/shifter/v1/badges') sweeps += 1;
    });

    for (let load = 0; load < 2; load += 1) {
      await page.goto('/dashboard');
      await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
      await page.waitForTimeout(3_500);
    }

    expect(sweeps).toBe(1);
  });

  test('a day saved from the tab still gets its badge celebrated on the next page', async ({ page }) => {
    const { user } = await worker();
    const today = new Date();
    const past = key(new Date(today.getFullYear(), today.getMonth(), today.getDate() - 2));

    await signIn(page, user);

    let sweeps = 0;

    page.on('request', (request) => {
      if (new URL(request.url()).pathname === '/shifter/v1/badges') sweeps += 1;
    });

    // The day's check is done, with nothing earned yet.
    await page.goto('/dashboard');
    await expect.poll(() => sweeps, { timeout: 15_000 }).toBe(1);

    // The first shift, dropped on a past day from the keyboard.
    const saved = page.waitForResponse(
      (response) => response.request().method() !== 'GET' && response.url().includes('/shifter/v1/days') && response.ok(),
    );

    await page.locator(`[data-day="${past}"]`).first().focus();
    await page.keyboard.press('1');
    await saved;

    await page.getByRole('navigation', { name: 'Main sections' }).getByRole('link', { name: 'Payouts' }).click();

    await expect(page.getByText('Badge unlocked')).toBeVisible({ timeout: 15_000 });
    expect(sweeps).toBe(2);
  });

  test('statistics from the calendar asks for nothing twice, and for the twelve months once', async ({ page }) => {
    const { user, shift } = await worker();

    await worked(user, shift, key(new Date()));
    await signIn(page, user);
    await page.goto('/dashboard');
    await expect(page.locator('[data-tour="tiles"]')).toBeVisible({ timeout: 15_000 });
    // Past the badge check, which belongs to the first page of the tab.
    await page.waitForTimeout(4_000);

    const asked: string[] = [];

    page.on('request', (request) => {
      if (isApi(request.url())) asked.push(`${request.method()} ${new URL(request.url()).pathname}${new URL(request.url()).search}`);
    });

    // A step inside the app, as a person takes it, not a fresh load of the page.
    await page.getByRole('button', { name: 'More' }).first().click();
    await page.getByRole('link', { name: 'Statistics' }).first().click();
    await expect(page.locator('.tile--hero')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('Twelve months')).toBeVisible({ timeout: 15_000 });
    await page.waitForTimeout(3_000);

    const reads = asked.filter((line) => line.startsWith('GET '));
    const twice = reads.filter((line, index) => reads.indexOf(line) !== index);
    const now = new Date();
    const clock = `GET /shifter/v1/days?from=${key(new Date(now.getFullYear(), now.getMonth(), now.getDate() - 1))}&to=${key(now)}`;
    // The frame reads yesterday and today for the clock on every page; the
    // rest of the family is the page's own.
    const days = reads.filter((line) => line.startsWith('GET /shifter/v1/days') && line !== clock);

    console.log(`statistics after the calendar: ${reads.length} reads\n${reads.join('\n')}`);

    expect(twice).toEqual([]);
    // The period, the one before it, and the months.
    expect(days).toHaveLength(3);
    expect(days.filter((line) => line.startsWith('GET /shifter/v1/days/monthly?'))).toHaveLength(1);
    expect(reads.length).toBeLessThanOrEqual(15);
  });

  test('when the months cannot be read, the card says so and the period stays', async ({ page }) => {
    const { user, shift } = await worker();
    const today = new Date();

    for (let back = 0; back < 3; back += 1) {
      await worked(user, shift, key(new Date(today.getFullYear(), today.getMonth() - back, 1)));
    }

    await signIn(page, user);

    // Refused on the first try and on the one retry the client makes.
    await page.route('**/shifter/v1/days/monthly?*', (route) =>
      route.fulfill({
        status: 429,
        headers: { 'Retry-After': '1', 'Content-Type': 'application/json' },
        body: JSON.stringify({ status: 429, error: 'TooManyRequests', message: 'Too many attempts. Wait a moment and try again.' }),
      }),
    );

    await page.goto('/stats');

    await expect(page.getByTestId('month-missing').first()).toBeVisible({ timeout: 20_000 });
    await expect(page.getByText('Twelve months')).toBeVisible();
    await expect(page.getByText('Some months could not be loaded. Open the page again to fill them in.')).toBeVisible();
    await expect(page.locator('.tile--hero')).toBeVisible();
  });
});

test.describe('a page that breaks', () => {
  test('keeps the frame, says so in the person’s language, and is reported once', async ({ page }) => {
    const user = await registerUser();

    await signIn(page, user);
    await page.addInitScript(() => localStorage.setItem('shifter.settings', JSON.stringify({ language: 'ru' })));

    // An answer of the wrong shape, which the trophy shelf does not survive.
    await page.route('**/shifter/v1/goals/history', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ weekly_streak: 0 }) }),
    );

    const reports: string[] = [];

    page.on('request', (request) => {
      if (request.url().endsWith('/shifter/v1/status/client-error')) reports.push(request.postData() ?? '');
    });

    await page.goto('/stats');

    await expect(page.getByTestId('page-crashed')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('Эту страницу не удалось показать.')).toBeVisible();
    await expect(page.getByText('This page couldn’t load')).toHaveCount(0);
    // The way elsewhere is still there.
    await expect(page.locator('header a[href="/dashboard"]').first()).toBeVisible();

    await page.waitForTimeout(3_000);

    expect(reports).toHaveLength(1);
    expect(JSON.parse(reports[0])).toMatchObject({ path: '/stats' });
  });

  test('a piece of code gone after a deploy reloads the page once, then shows the plate inside the frame', async ({ page }) => {
    const user = await registerUser();

    await apiPost(user.token, '/rosters', { title: 'Бар' });
    await signIn(page, user);

    const loaded = new Set<string>();

    page.on('response', (response) => {
      if (response.ok() && response.url().includes('/_next/static/chunks/')) loaded.add(new URL(response.url()).pathname);
    });

    await page.goto('/roster');

    const settings = page.getByRole('button', { name: 'Settings' });

    await expect(settings).toBeEnabled({ timeout: 15_000 });
    await page.waitForLoadState('networkidle');

    // The deploy: whatever this tab has not fetched yet is gone, and stays
    // gone however many times the loader asks for it again.
    const before = new Set(loaded);

    await page.route('**/_next/static/chunks/**', (route) =>
      before.has(new URL(route.request().url()).pathname) ? route.continue() : route.fulfill({ status: 404, body: '' }),
    );

    let loads = 0;

    page.on('load', () => (loads += 1));

    const reports: string[] = [];

    page.on('request', (request) => {
      if (request.url().endsWith('/shifter/v1/status/client-error')) reports.push(request.postData() ?? '');
    });

    await settings.click();
    await page.waitForEvent('load', { timeout: 15_000 });

    // Reloaded once; the same click again meets the same missing file and is
    // not reloaded a second time.
    await expect(settings).toBeEnabled({ timeout: 15_000 });
    await settings.click();

    await expect(page.getByTestId('page-crashed')).toBeVisible({ timeout: 15_000 });
    await expect(page.locator('header a[href="/dashboard"]').first()).toBeVisible();

    await page.waitForTimeout(2_000);

    expect(loads).toBe(1);
    expect(reports).toHaveLength(1);
  });
});
