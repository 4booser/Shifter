import { Page, expect, test } from '@playwright/test';

import { E2eUser, apiPost, apiPut, createShiftTemplate, registerUser, signIn, someAddress } from './helpers';

/**
 * The web on a phone, and on the widths between a phone and a laptop.
 *
 * Nothing here is a picture: the screens job shoots those on Linux. These are
 * the measurements the pictures could only hint at — a page wider than the
 * window, a tab past the edge of it, a month two screens down.
 */

const BASE = process.env['E2E_BASE'] ?? 'http://localhost:5208';

type Lang = 'en' | 'ru' | 'uk';

/** An example account, with a year of invented work in it: the densest every page gets. */
async function demoUser(): Promise<E2eUser> {
  const response = await fetch(`${BASE}/shifter/v1/demo`, {
    method: 'POST',
    headers: { 'X-Forwarded-For': someAddress() },
  });

  if (!response.ok) throw new Error(`demo failed: ${response.status}`);

  const session = (await response.json()) as { access_token: string };

  return { login: 'demo', password: '', session, token: session.access_token };
}

/** Somebody who has just been through the first run: one place, one shift, a fortnight planned and nothing worked. */
async function newcomer(): Promise<E2eUser> {
  const user = await registerUser();
  const place = (await apiPost(user.token, '/locations', {
    name: 'Bar',
    address: null,
    colour: '#4f46e5',
    pay_period: 'monthly',
    pay_day: 10,
    pay_anchor: null,
    overtime_weekly_hours: 40,
    overtime_multiplier: 1.5,
    night_multiplier: 1,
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
  })) as { id: number };

  const shift = (await apiPost(user.token, '/shifts', {
    name: 'Bar',
    symbol: '🍸',
    location_id: place.id,
    colour: null,
    start_time: '18:00',
    end_time: '23:00',
    salary_period: 'hour',
    salary_amount: 100,
    break_minutes: 0,
    auto_clock: false,
  })) as { id: number };

  for (let ahead = 1; ahead <= 14; ahead += 3) {
    const day = new Date();

    day.setDate(day.getDate() + ahead);

    const key = `${day.getFullYear()}-${String(day.getMonth() + 1).padStart(2, '0')}-${String(day.getDate()).padStart(2, '0')}`;

    await apiPut(user.token, `/days/${key}`, {
      shifts: [{ shift_id: shift.id, worked: false, needs_cover: false, actual_start: null, actual_end: null, break_minutes: null, revenue: null }],
      sales: [],
      tips: null,
      tips_cash: null,
      deductions: 0,
      deduction_reason: null,
      note: null,
    });
  }

  return user;
}

async function speak(page: Page, language: Lang, fontScale = 15): Promise<void> {
  await page.addInitScript(
    ([lang, scale]) => localStorage.setItem('shifter.settings', JSON.stringify({ language: lang, fontScale: scale })),
    [language, fontScale] as const,
  );
}

/** How far the page reaches past the window, in pixels: zero is the only right answer. */
const overflow = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);

const tabBar = (page: Page) => page.locator('nav[aria-label]').last();

/** The calendar's month and year, over the grid. */
const monthHeading = (page: Page) => page.locator('[data-day]').first().locator('xpath=ancestor::*[.//h1][1]').locator('h1').first();

test.describe('the tab bar on a phone', () => {
  test.use({ serviceWorkers: 'block' });

  for (const width of [320, 360, 375, 390]) {
    for (const language of ['ru', 'uk'] as const) {
      for (const fontScale of [13, 15, 18]) {
        test(`fits ${width}px in ${language} at text size ${fontScale}`, async ({ page }) => {
          await page.setViewportSize({ width, height: 740 });

          const user = await registerUser();

          await createShiftTemplate(user.token);
          await signIn(page, user);
          await speak(page, language, fontScale);
          await page.goto('/payouts');

          const bar = tabBar(page);

          await expect(bar).toBeVisible();

          const cells = bar.locator(':scope > a, :scope > button');

          await expect(cells).toHaveCount(5);

          const box = (await bar.boundingBox())!;

          expect(box.x).toBeGreaterThanOrEqual(0);
          expect(box.x + box.width).toBeLessThanOrEqual(width);
          expect(await bar.evaluate((nav) => nav.scrollWidth - nav.clientWidth)).toBe(0);

          // A visible gap between one label and the next.
          const labels = await cells.locator('span').evaluateAll((spans) => spans.map((span) => span.getBoundingClientRect()));

          for (let i = 1; i < labels.length; i += 1) expect(labels[i].left - labels[i - 1].right).toBeGreaterThanOrEqual(2);

          for (const cell of await cells.all()) {
            const at = (await cell.boundingBox())!;

            // Wholly on screen, and at least a thumb wide.
            expect(at.x).toBeGreaterThanOrEqual(0);
            expect(at.x + at.width).toBeLessThanOrEqual(width + 0.5);
            expect(at.width).toBeGreaterThanOrEqual(44);

            const label = cell.locator('span').last();
            const metrics = await label.evaluate((span) => {
              const style = getComputedStyle(span);

              return { size: parseFloat(style.fontSize), line: parseFloat(style.lineHeight), height: span.getBoundingClientRect().height };
            });

            // One line, and no smaller than 11px at the standard size.
            expect(metrics.height).toBeLessThan(metrics.line * 1.5);
            if (fontScale >= 15) expect(metrics.size).toBeGreaterThanOrEqual(11);
          }

          expect(await overflow(page)).toBe(0);
        });
      }
    }
  }

  test('says which page is open and reaches the rest through «More»', async ({ page }) => {
    await page.setViewportSize({ width: 360, height: 740 });

    const user = await registerUser();

    await createShiftTemplate(user.token);
    await signIn(page, user);
    await page.goto('/payouts');

    const bar = tabBar(page);

    await expect(bar.getByRole('link', { name: 'Payouts' })).toHaveAttribute('aria-current', 'page');
    await expect(bar.getByRole('link', { name: 'Calendar' })).not.toHaveAttribute('aria-current', 'page');

    // The two navs are told apart by name.
    const names = await page.locator('nav[aria-label]').evaluateAll((navs) => navs.map((nav) => nav.getAttribute('aria-label')));

    expect(new Set(names).size).toBe(names.length);

    const more = bar.getByRole('button', { name: 'More' });

    await more.click();
    await expect(more).toHaveAttribute('aria-expanded', 'true');

    const record = page.getByRole('link', { name: 'Your record' });

    await expect(record).toBeInViewport();
    await record.click();
    await expect(page).toHaveURL(/\/cv$/);

    // «More» now names the page that is open under it, and the sheet went with the page it was opened over.
    await expect(page.getByRole('link', { name: 'Your record' })).toHaveCount(0);
    await bar.getByRole('button', { name: 'More' }).click();
    await expect(page.getByRole('link', { name: 'Your record' })).toHaveAttribute('aria-current', 'page');

    // The next Tab from «More» goes into the sheet; Escape shuts it and hands
    // focus back to the button rather than dropping it on the page.
    await bar.getByRole('button', { name: 'More' }).focus();
    await page.keyboard.press('Tab');
    expect(await page.evaluate(() => document.activeElement?.closest('#more-sheet') !== null)).toBe(true);
    await page.keyboard.press('Escape');
    await expect(page.getByRole('link', { name: 'Your record' })).toHaveCount(0);
    await expect(bar.getByRole('button', { name: 'More' })).toBeFocused();
  });
});

test.describe('the header between a phone and a laptop', () => {
  test.use({ serviceWorkers: 'block' });

  for (const width of [768, 800, 1024, 1180, 1280, 1300]) {
    for (const language of ['ru', 'uk', 'en'] as const) {
      test(`fits ${width}px in ${language}`, async ({ page }) => {
        await page.setViewportSize({ width, height: 800 });

        const user = await registerUser();

        await createShiftTemplate(user.token);
        await signIn(page, user);
        await speak(page, language);
        await page.goto('/stats');

        const header = page.locator('header').first();

        await expect(header).toBeVisible();
        expect(await overflow(page)).toBe(0);

        // Search, the eye and the account are always in the window.
        for (const name of [/^(Command palette|Командная палитра|Командна палітра)$/, /^(Hide amounts|Скрывать суммы|Приховувати суми)$/, /^(Account|Аккаунт|Акаунт)$/]) {
          const button = header.getByRole('button', { name });
          const at = (await button.boundingBox())!;

          expect(at.x).toBeGreaterThanOrEqual(0);
          expect(at.x + at.width).toBeLessThanOrEqual(width);
        }

        // No label wraps, and the pill never stands taller than the bar.
        const head = (await header.boundingBox())!;
        const nav = header.locator('nav');

        for (const item of await nav.locator('a, button').all()) {
          const at = (await item.boundingBox())!;

          expect(at.height).toBeLessThan(40);
        }

        const pill = (await nav.locator('.nav-pill').boundingBox())!;

        expect(pill.y).toBeGreaterThanOrEqual(head.y);
        expect(pill.y + pill.height).toBeLessThanOrEqual(head.y + head.height);

        await expect(nav.getByRole('link', { name: /Statistics|Статистика/ })).toHaveCount(0);
        await expect(nav.locator('[aria-expanded]')).toHaveAttribute('data-active', 'true');

        // Open, the menu stays inside the window too.
        await nav.locator('[aria-expanded]').click();

        const menu = (await page.locator('#more-menu').boundingBox())!;

        expect(menu.x).toBeGreaterThanOrEqual(0);
        expect(menu.x + menu.width).toBeLessThanOrEqual(width);
        expect(await overflow(page)).toBe(0);
      });
    }
  }

  test('opens «More» as a menu and marks the page', async ({ page }) => {
    await page.setViewportSize({ width: 1024, height: 800 });

    const user = await registerUser();

    await createShiftTemplate(user.token);
    await signIn(page, user);
    await page.goto('/gigs');

    const nav = page.locator('header nav');

    await expect(nav.getByRole('link', { name: 'Gigs' })).toHaveAttribute('aria-current', 'page');
    await nav.getByRole('button', { name: 'More' }).click();
    await nav.getByRole('link', { name: 'Bank' }).click();
    await expect(page).toHaveURL(/\/bank$/);

    // A press outside shuts it.
    await nav.getByRole('button', { name: 'More' }).click();
    await expect(nav.getByRole('link', { name: 'Statistics' })).toBeVisible();
    await page.mouse.click(500, 600);
    await expect(nav.getByRole('link', { name: 'Statistics' })).toHaveCount(0);
  });
});

test.describe('no page wider than a phone', () => {
  test.use({ serviceWorkers: 'block' });

  const PAGES = [
    '/dashboard', '/schedule', '/gigs', '/payouts', '/bank', '/stats', '/wrapped', '/cv', '/report',
    '/compare', '/assistant', '/contract', '/account', '/roster', '/team', '/webhooks', '/whats-new',
  ];

  for (const width of [320, 360]) {
    test(`signed in, at ${width}px`, async ({ page }) => {
      test.setTimeout(120_000);
      await page.setViewportSize({ width, height: 740 });

      const user = await demoUser();

      await signIn(page, user);
      await speak(page, 'ru');

      for (const path of PAGES) {
        await page.goto(path);
        await page.waitForLoadState('networkidle');
        await page.waitForTimeout(300);

        expect(await overflow(page), path).toBe(0);
      }
    });
  }

  for (const width of [320, 360, 390]) {
    test(`signed out, at ${width}px`, async ({ browser }) => {
      const context = await browser.newContext({ viewport: { width, height: 740 }, isMobile: true, hasTouch: true, serviceWorkers: 'block' });
      const page = await context.newPage();

      for (const path of ['/', '/login', '/register']) {
        await page.goto(path);
        await page.waitForLoadState('networkidle');

        expect(await overflow(page), path).toBe(0);
        // The page itself, not only what reaches past it: no sideways swipe.
        expect(await page.evaluate(() => window.innerWidth), path).toBe(width);
      }

      // On the landing's gig demo the button and the title are both on screen at 320.
      if (width === 320) {
        await page.goto('/');
        const button = page.getByRole('button', { name: 'Я выйду' }).first();

        await button.scrollIntoViewIfNeeded();

        const at = (await button.boundingBox())!;

        expect(at.x + at.width).toBeLessThanOrEqual(width);
        expect(await page.getByText('Бармен на закрытие').evaluate((title) => title.scrollWidth <= title.clientWidth)).toBe(true);
      }

      await context.close();
    });
  }
});

test.describe('the calendar on a phone', () => {
  test.use({ serviceWorkers: 'block' });

  for (const [width, height] of [[390, 844], [320, 640]] as const) {
    test(`starts on the first screen for a newcomer at ${width}×${height}`, async ({ page }) => {
      await page.setViewportSize({ width, height });

      const user = await newcomer();

      await signIn(page, user);
      await speak(page, 'ru');
      await page.goto('/dashboard');
      await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
      await page.waitForLoadState('networkidle');
      await page.waitForTimeout(600);

      // The month's own heading, whole, on the first screen.
      const heading = (await monthHeading(page).boundingBox())!;

      expect(heading.y + heading.height).toBeLessThanOrEqual(height);
      if (width === 390) expect(heading.y).toBeLessThanOrEqual(600);

      // Nothing on the strip is a zero waiting for a worked day.
      const tiles = page.locator('[data-tour="tiles"] .tile');

      expect(await tiles.count()).toBeLessThanOrEqual(4);
      await expect(page.locator('[data-tour="tiles"]').getByText(/^(Серия|Лучший день|Чаевые)$/i)).toHaveCount(0);
    });

    /*
     * The example's strip reads differently from one day to the next: the
     * month's money grows past five figures and wraps the goal's line, the
     * payday counts down, the reminder counts the days left without tips.
     * The same code fit one week and not the next, so the browser's day is
     * pinned to several days of the month, today among them.
     *
     * Only the browser's day: the example is invented around the server's own
     * today, which nothing here can move, so the month is always as far worked
     * as it really is. The browser keeps the server's zone, so that «today»
     * here is the day the server built the example for and not the day before
     * it late in the evening in UTC.
     */
    test.describe(`the example at ${width}×${height}`, () => {
      test.use({ timezoneId: 'Europe/Kyiv' });

      for (const day of ['the 1st', 'the 12th', 'today', 'the last day'] as const) {
        test(`starts on the first screen on ${day}`, async ({ page }) => {
          // The server's month, as Kyiv has it now.
          const [year, month, today] = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv' })
            .format(new Date())
            .split('-')
            .map(Number);
          const date =
            day === 'the 1st'
              ? 1
              : day === 'the 12th'
                ? 12
                : day === 'today'
                  ? today
                  : new Date(Date.UTC(year, month, 0)).getUTCDate();

          // Noon in UTC is the afternoon in Kyiv, summer or winter: the same date in both.
          await page.clock.setFixedTime(new Date(Date.UTC(year, month - 1, date, 12)));
          await page.setViewportSize({ width, height });
          await signIn(page, await demoUser());
          await speak(page, 'ru');
          await page.goto('/dashboard');
          await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
          await page.waitForLoadState('networkidle');
          await page.waitForTimeout(600);

          // The example carries its banner and a reminder above everything, and
          // the month's heading still makes the first screen.
          const heading = (await monthHeading(page).boundingBox())!;

          expect(heading.y + heading.height).toBeLessThanOrEqual(height);
        });
      }
    });
  }

  test('shows a newcomer on a wide screen no tile still waiting for a worked day', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await signIn(page, await newcomer());
    await page.goto('/dashboard');
    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await page.waitForLoadState('networkidle');

    const tiles = page.locator('[data-tour="tiles"] .tile');

    await expect(tiles.first()).toBeVisible();
    expect(await tiles.count()).toBeLessThanOrEqual(6);

    for (const name of ['Streak', 'Best day', 'Tips', 'Twelve weeks', 'Guests served', 'Shortest rest']) {
      await expect(page.locator('[data-tour="tiles"]').getByText(name, { exact: true })).toHaveCount(0);
    }
  });

  test('keeps all twenty tiles on a wide screen once a day is worked', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await signIn(page, await demoUser());
    await page.goto('/dashboard');
    await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
    await expect(page.locator('[data-tour="tiles"] .tile')).toHaveCount(20, { timeout: 10_000 });
  });

  test('saves the four plus one when a tile is switched on from a phone', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await signIn(page, await demoUser());
    await page.goto('/dashboard');
    await expect(page.locator('[data-tour="tiles"] .tile')).toHaveCount(4, { timeout: 15_000 });

    await page.locator('[data-tour="tiles"]').getByRole('button', { name: 'Tiles' }).click();
    await page.getByRole('switch', { name: 'Tips' }).click();

    const saved = await page.evaluate(() => JSON.parse(localStorage.getItem('shifter.settings') ?? '{}').dashboardTiles);

    expect(saved).toEqual(['today', 'pace', 'payday', 'goal', 'tips']);
  });
});

test.describe('the gig board on a phone', () => {
  test.use({ serviceWorkers: 'block' });

  for (const width of [320, 360, 375, 390]) {
    for (const language of ['ru', 'uk'] as const) {
      test(`is no wider than ${width}px in ${language}, counts on the tabs included`, async ({ page }) => {
        await page.setViewportSize({ width, height: 844 });

        const user = await registerUser();

        await signIn(page, user);
        await speak(page, language);
        // Twelve listings and twelve replies: the widest the tabs get.
        await page.route('**/shifter/v1/gigs/mine', (route) => route.fulfill({ json: new Array(12).fill({ gig: {}, replies: [] }) }));
        await page.route('**/shifter/v1/gigs/replies', (route) => route.fulfill({ json: new Array(12).fill({}) }));
        await page.goto('/gigs');
        await page.waitForLoadState('networkidle');

        expect(await overflow(page)).toBe(0);

        // The month and its arrows stay on one line.
        const previous = (await page.getByRole('button', { name: 'Назад', exact: true }).first().boundingBox())!;
        const next = (await page.getByRole('button', { name: /^Вперё?е?д$/ }).first().boundingBox())!;

        expect(Math.abs(previous.y - next.y)).toBeLessThan(2);
      });
    }
  }

  test('shows the board on the first screen, with the filters folded', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });

    const user = await registerUser();

    await signIn(page, user);
    await speak(page, 'ru');
    await page.route(/\/shifter\/v1\/gigs\?from=/, (route) => route.fulfill({ json: [] }));
    await page.goto('/gigs');
    await page.waitForLoadState('networkidle');

    // Folded: not one trade chip until the filters are asked for.
    await expect(page.getByRole('button', { name: /Бармен/ })).toHaveCount(0);

    // An empty window, whatever other runs have posted: the empty state is
    // the case that used to be a card inside a card with two headings.
    const empty = page.getByText('В этом окне подработок нет');

    await expect(empty).toBeVisible();

    // It starts above the tab bar, on the first screen.
    const bar = (await tabBar(page).boundingBox())!;
    const card = empty.locator('xpath=ancestor::*[contains(concat(" ", @class, " "), " card ")][1]');
    const at = (await card.boundingBox())!;

    expect(at.y).toBeLessThan(bar.y);

    // One card, one heading.
    await expect(page.getByText('Пока тихо')).toHaveCount(0);
    expect(await empty.evaluate((title) => title.closest('.card')?.parentElement?.closest('.card') ?? null)).toBeNull();

    const filters = page.getByRole('button', { name: 'Фильтры' });

    await filters.click();
    await expect(filters).toHaveAttribute('aria-expanded', 'true');
    await expect(page.getByRole('button', { name: /Бармен/ }).first()).toBeVisible();
  });
});

test.describe('payouts on a phone', () => {
  test.use({ serviceWorkers: 'block' });

  for (const [width, tallest] of [[390, 120], [320, 160]] as const) {
    test(`keeps a period's words readable at ${width}px`, async ({ page }) => {
      await page.setViewportSize({ width, height: 844 });
      await signIn(page, await demoUser());
      await speak(page, 'ru');
      await page.goto('/payouts');
      await page.waitForLoadState('networkidle');

      const texts = page.getByTestId('period-text');

      await expect(texts.first()).toBeVisible({ timeout: 15_000 });

      for (const text of await texts.all()) {
        const box = (await text.boundingBox())!;
        const row = (await text.locator('xpath=ancestor::li[1]').boundingBox())!;

        expect(box.width).toBeGreaterThanOrEqual(180);
        expect(row.height).toBeLessThanOrEqual(tallest);
      }

      // The buttons stay a real target.
      for (const button of await page.locator('li button.btn-sm').all()) {
        const at = (await button.boundingBox())!;

        expect(at.height).toBeGreaterThanOrEqual(24);
      }

      expect(await overflow(page)).toBe(0);
    });
  }
});

test.describe('the Google button on a phone', () => {
  test.use({ serviceWorkers: 'block' });

  /** Google, played by a div as wide as it was asked to be: no network, and the width is the thing under test. */
  async function fakeGoogle(page: Page): Promise<void> {
    await page.route('**/shifter/v1/auth/google/config', (route) => route.fulfill({ json: { client_id: 'e2e.apps.googleusercontent.com' } }));
    await page.addInitScript(() => {
      (window as unknown as { google: unknown }).google = {
        accounts: {
          id: {
            initialize: () => undefined,
            renderButton: (parent: HTMLElement, options: { width: number }) => {
              const button = document.createElement('div');

              button.dataset['testid'] = 'gsi';
              button.style.width = `${options.width}px`;
              button.style.height = '40px';
              parent.appendChild(button);
            },
          },
        },
      };
    });
  }

  for (const path of ['/login', '/register']) {
    for (const width of [320, 360, 375, 390]) {
      test(`keeps ${path} inside ${width}px`, async ({ page }) => {
        await page.setViewportSize({ width, height: 800 });
        await fakeGoogle(page);
        await page.goto(path);

        const gsi = page.getByTestId('gsi');

        await expect(gsi).toBeVisible();

        const card = (await page.locator('.card').first().boundingBox())!;

        // The page's own margin on both sides, as without the button.
        expect(card.x).toBeGreaterThanOrEqual(14.5);
        expect(card.x + card.width).toBeLessThanOrEqual(width - 14.5);

        // As wide as the button under the form, and starting where it starts.
        const google = (await gsi.boundingBox())!;
        const submit = (await page.locator('button[type="submit"]').first().boundingBox())!;

        expect(Math.abs(google.width - submit.width)).toBeLessThanOrEqual(2);
        expect(Math.abs(google.x - submit.x)).toBeLessThanOrEqual(2);
      });
    }
  }
});

test.describe('the year in squares', () => {
  test.use({ serviceWorkers: 'block' });

  test('is one tab stop on the statistics, walked with the arrows', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 900 });
    await signIn(page, await demoUser());
    await page.goto('/stats');

    const cells = page.locator('[role="group"] button[data-date]');

    await expect(cells.first()).toBeAttached({ timeout: 15_000 });
    await page.waitForLoadState('networkidle');

    expect(await cells.evaluateAll((all) => all.filter((cell) => (cell as HTMLElement).tabIndex === 0).length)).toBe(1);

    const stops = await page.evaluate(
      () =>
        [...document.querySelectorAll<HTMLElement>('a[href], button:not([disabled]), input:not([disabled]), select, textarea, [tabindex]')]
          .filter((element) => element.tabIndex >= 0 && element.offsetParent !== null).length,
    );

    expect(stops).toBeLessThanOrEqual(50);

    const entry = cells.and(page.locator('[tabindex="0"]'));
    const from = (await entry.getAttribute('data-date'))!;

    await entry.focus();
    await page.keyboard.press('ArrowLeft');

    const moved = await page.evaluate(() => (document.activeElement as HTMLElement).dataset['date']);
    const expected = new Date(`${from}T12:00:00Z`);

    expected.setUTCDate(expected.getUTCDate() - 7);
    expect(moved).toBe(expected.toISOString().slice(0, 10));

    // A click chooses the day and stays on the page; the way to it is a button.
    await page.locator(`button[data-date="${moved}"]`).click();
    await expect(page).toHaveURL(/\/stats$/);
    await page.getByRole('button', { name: 'Open the day' }).click();
    await expect(page).toHaveURL(/\/dashboard$/);
  });

  test('lets the cells shrink with a mouse on a wide screen, so a full year fits the card', async ({ page }) => {
    // The demo holds fewer weeks than a year, so the year itself cannot be
    // what is measured here: the floor is, and it is off where a pointer is fine.
    await page.setViewportSize({ width: 1280, height: 900 });
    await signIn(page, await demoUser());
    await page.goto('/stats');
    await expect(page.locator('[role="group"] button[data-date]').first()).toBeAttached({ timeout: 15_000 });

    expect(await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--heat-min').trim())).toBe('0px');

    await page.setViewportSize({ width: 390, height: 844 });

    expect(await page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--heat-min').trim())).toBe('20px');
  });

  for (const path of ['/stats', '/wrapped']) {
    test(`keeps a finger's width on ${path} at 390px and scrolls instead`, async ({ page }) => {
      await page.setViewportSize({ width: 390, height: 844 });
      await signIn(page, await demoUser());
      await page.goto(path);

      const cells = page.locator('[role="group"] button[data-date]');

      await expect(cells.first()).toBeAttached({ timeout: 15_000 });
      await page.waitForLoadState('networkidle');

      const size = await cells.evaluateAll((all) => Math.min(...all.map((cell) => cell.getBoundingClientRect().width)));

      expect(size).toBeGreaterThanOrEqual(19.9);
      expect(await cells.evaluateAll((all) => all.filter((cell) => (cell as HTMLElement).tabIndex === 0).length)).toBe(1);

      const strip = await cells.first().evaluate((cell) => {
        let box: HTMLElement | null = cell.parentElement;

        while (box !== null && getComputedStyle(box).overflowX !== 'auto') box = box.parentElement;

        return box === null ? null : { scroll: box.scrollWidth, client: box.clientWidth, left: box.scrollLeft };
      });

      expect(strip).not.toBeNull();
      expect(strip!.scroll).toBeGreaterThan(strip!.client);
      // Open on the freshest weeks, not on a year ago.
      expect(strip!.left).toBeGreaterThan(0);
      expect(await overflow(page)).toBe(0);
    });
  }
});
