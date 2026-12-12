import { Page, Response, expect, test } from '@playwright/test';

import { apiPost, apiPut, createShiftTemplate, registerUser, signIn, todayKey } from './helpers';

/** Letters Ukrainian does not have: a line holding one on a Ukrainian page was left in Russian. */
const RUSSIAN_ONLY = /[ыэъё]/i;

interface Brief {
  body: string;
  written_at: string;
}

/** The next brief the page asks for in this language. */
function briefIn(page: Page, lang: string): Promise<Response> {
  return page.waitForResponse(
    (response) => response.url().includes('/shifter/v1/brief/today') && response.url().includes(`lang=${lang}`),
    { timeout: 15_000 },
  );
}

/** Lines of the page with a letter only Russian has. The account's own names are Latin, so every such line is ours. */
async function russianLines(page: Page): Promise<string[]> {
  const text = await page.evaluate(() => document.body.innerText);

  return text.split('\n').filter((line) => RUSSIAN_ONLY.test(line));
}

test('a language switch on the dashboard brings the brief in the new language and the first one back unwritten', async ({ page }) => {
  const user = await registerUser();
  const shift = await createShiftTemplate(user.token, { autoClock: false });

  // A worked day today, so the brief has a month to talk about. Names are
  // Latin: what a person calls their place is theirs and is not translated.
  await apiPost(user.token, '/locations', {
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
    holiday_country: '',
    tip_out_of_tips_percent: 0,
    tip_out_of_sales_percent: 0,
    meal_deduction: 0,
    tax_percent: 0,
    tax_tips: false,
    holiday_percent: 0,
    currency: null,
  });

  await apiPut(user.token, `/days/${todayKey()}`, {
    shifts: [{
      shift_id: shift,
      worked: true,
      needs_cover: false,
      actual_start: null,
      actual_end: null,
      break_minutes: null,
      revenue: null,
    }],
    sales: [],
    tips: 350,
    tips_cash: null,
    deductions: 0,
    deduction_reason: null,
    note: null,
  });

  await signIn(page, user);
  await page.addInitScript(() => {
    // Only on the first load: the switch below is the person's, and a reload
    // must not undo it.
    if (localStorage.getItem('shifter.settings') === null) {
      localStorage.setItem('shifter.settings', JSON.stringify({ theme: 'light', language: 'ru' }));
    }
  });

  const russianAsked = briefIn(page, 'ru');

  await page.goto('/dashboard');

  const russian = (await (await russianAsked).json()) as Brief;

  expect(russian.body).toMatch(/^В этом месяце/);
  // Said at all: a server without it would compare nothing with nothing below.
  expect(russian.written_at).toMatch(/^\d{4}-\d{2}-\d{2}T/);

  // The same day, in Ukrainian, from the settings.
  const ukrainianAsked = briefIn(page, 'uk');

  await page.getByRole('button', { name: 'Настройки' }).first().click();
  await page.getByRole('button', { name: 'Українська' }).click();
  await page.keyboard.press('Escape');

  const ukrainian = (await (await ukrainianAsked).json()) as Brief;

  expect(ukrainian.body).toMatch(/^Цього місяця/);
  await expect(page.getByText(ukrainian.body.slice(0, 20))).toBeVisible();

  await page.waitForLoadState('networkidle');
  expect(await russianLines(page)).toEqual([]);

  await page.goto('/assistant');
  await page.waitForLoadState('networkidle');
  expect(await russianLines(page)).toEqual([]);

  // Back to Russian: the day's Russian words were kept beside the Ukrainian
  // ones, so they are read back rather than written again.
  await page.evaluate(() => {
    const stored = JSON.parse(localStorage.getItem('shifter.settings') ?? '{}') as Record<string, unknown>;

    localStorage.setItem('shifter.settings', JSON.stringify({ ...stored, language: 'ru' }));
  });

  const againAsked = briefIn(page, 'ru');

  await page.goto('/dashboard');

  const again = (await (await againAsked).json()) as Brief;

  expect(again.written_at).toBe(russian.written_at);

  // And Ukrainian once more: its own row, not a fresh one either.
  const ukrainianAgainAsked = briefIn(page, 'uk');

  await page.getByRole('button', { name: 'Настройки' }).first().click();
  await page.getByRole('button', { name: 'Українська' }).click();

  expect(((await (await ukrainianAgainAsked).json()) as Brief).written_at).toBe(ukrainian.written_at);
});
