import { Page, expect, test } from '@playwright/test';

import { E2eUser, apiGet, apiPost, apiPut, openDashboard, registerUser, signIn, todayKey } from './helpers';

// The site's service worker, once it has taken the page over, sends the page's
// requests itself, where page.route never sees them; whether it has taken over
// by the time a request goes is a race. Without it every request is the page's.
test.use({ serviceWorkers: 'block' });

/*
 * Everything that puts days on the calendar in bulk — a calendar file, a rota
 * generator, a spreadsheet, a photographed rota — against days that are
 * already filled in. Each of them used to decide from what the page happened
 * to have loaded, so the outcome turned on which month was on screen: a second
 * import took the first one off again, and a day outside the grid was written
 * back blank. Every answer here is read from the API, not from the screen.
 *
 * One account for the file, on purpose: registration is limited per address,
 * and the tests keep out of each other's way by using a template each.
 */

let user: E2eUser;

test.beforeAll(async () => {
  user = await registerUser();
});

// The price of the one account. Opening the dashboard is some thirty requests,
// and an account has a bucket of 120 that refills three a second: the openings
// of this file back to back, with an import each, run it dry, and the last
// test is refused with a 429 that has nothing to do with what it checks. A
// pause before each lets the bucket catch up.
test.beforeEach(async () => {
  await new Promise((resolve) => setTimeout(resolve, 6_000));
});

const key = (date: Date): string =>
  `${date.getFullYear()}-${`${date.getMonth() + 1}`.padStart(2, '0')}-${`${date.getDate()}`.padStart(2, '0')}`;

/** Days from today, in the browser's own calendar. */
const fromToday = (days: number): string => {
  const date = new Date();

  date.setDate(date.getDate() + days);

  return key(date);
};

/** The fifteenth, so many months back: never inside the grid on screen. */
const monthsBack = (months: number): string => {
  const date = new Date();

  date.setDate(15);
  date.setMonth(date.getMonth() - months);

  return key(date);
};

/** A second date in the month on screen, whichever side of today has room. */
const besideToday = (): string => fromToday(new Date().getDate() <= 15 ? 1 : -1);

const template = async (name: string, start: string, end: string): Promise<number> => {
  const shift = (await apiPost(user.token, '/shifts', {
    name,
    symbol: null,
    location_id: null,
    colour: null,
    start_time: start,
    end_time: end,
    salary_period: 'hour',
    salary_amount: 100,
    break_minutes: 0,
  })) as { id: number };

  return shift.id;
};

interface Day {
  date: string;
  version: number;
  tips: number | null;
  tips_cash: number | null;
  note: string | null;
  colour: string | null;
  shifts: {
    shift_id: number;
    worked: boolean;
    actual_start: string | null;
    actual_end: string | null;
    revenue: number | null;
    guests: number | null;
    zone: string;
    break_minutes: number;
  }[];
  sales: { sales_id: number; quantity: number }[];
}

interface Range {
  days: Day[];
  events: { name: string; start_date: string; end_date: string; start_time: string | null }[];
}

const range = async (from: string, to: string): Promise<Range> =>
  (await apiGet(user.token, `/days?from=${from}&to=${to}`)) as Range;

const dayOn = async (date: string): Promise<Day | undefined> =>
  (await range(date, date)).days.find((day) => day.date === date);

/** A day with everything on it an import has ever taken off: the clock, the takings, the covers, the section, a sale, tips and a note. */
const fillDay = async (date: string, shiftId: number, salesId: number): Promise<Day> => {
  await apiPut(user.token, `/days/${date}`, {
    shifts: [
      {
        shift_id: shiftId,
        worked: true,
        needs_cover: false,
        actual_start: '18:00',
        actual_end: '02:30',
        break_minutes: 30,
        revenue: 12000,
        guests: 40,
        zone: 'bar',
      },
    ],
    sales: [{ sales_id: salesId, quantity: 3 }],
    tips: 500,
    tips_cash: 200,
    tip_pool: null,
    deductions: 0,
    deduction_reason: null,
    note: 'keep me',
    colour: null,
  });

  return (await dayOn(date)) as Day;
};

/** What of a day an import has no business changing. */
const kept = (day: Day | undefined) =>
  day === undefined
    ? undefined
    : {
        tips: day.tips,
        tips_cash: day.tips_cash,
        note: day.note,
        shifts: day.shifts.map((entry) => ({
          shift_id: entry.shift_id,
          worked: entry.worked,
          actual_start: entry.actual_start,
          actual_end: entry.actual_end,
          revenue: entry.revenue,
          guests: entry.guests,
          zone: entry.zone,
          break_minutes: entry.break_minutes,
        })),
        sales: day.sales.map((entry) => ({ sales_id: entry.sales_id, quantity: entry.quantity })),
      };

const stamp = (date: string, time: string): string => `${date.replaceAll('-', '')}T${time.replace(':', '')}00`;

const calendarFile = (events: { summary: string; date: string; start: string; end: string }[]) => ({
  name: 'rota.ics',
  mimeType: 'text/calendar',
  buffer: Buffer.from(
    [
      'BEGIN:VCALENDAR',
      'VERSION:2.0',
      ...events.flatMap((event) => [
        'BEGIN:VEVENT',
        `SUMMARY:${event.summary}`,
        `DTSTART:${stamp(event.date, event.start)}`,
        `DTEND:${stamp(event.date, event.end)}`,
        'END:VEVENT',
      ]),
      'END:VCALENDAR',
    ].join('\r\n'),
  ),
});

const open = async (page: Page, button: string) => {
  await page.getByRole('button', { name: button, exact: true }).click();

  return page.locator('dialog[open]');
};

test('a calendar file brought in twice leaves every shift standing and makes no second event', async ({ page }) => {
  const shift = await template('Rota', '09:00', '17:00');
  const [first, second] = [todayKey(), besideToday()].sort();

  // The earlier date already carries the shift, with a clock typed on it: the
  // one the old toggle read as «take them all off».
  await apiPut(user.token, `/days/${first}`, {
    shifts: [
      {
        shift_id: shift,
        worked: true,
        needs_cover: false,
        actual_start: '09:10',
        actual_end: '17:40',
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

  const file = calendarFile([
    { summary: 'Rota', date: first, start: '09:00', end: '17:00' },
    { summary: 'Rota', date: second, start: '09:00', end: '17:00' },
    { summary: 'Dentist', date: second, start: '18:00', end: '19:00' },
  ]);

  await signIn(page, user);
  await openDashboard(page);

  const dialog = await open(page, 'Import from a calendar (.ics)');

  // After the 15th the second date is yesterday, and a day gone by is taken
  // only when asked for: it would be counted as worked, with its money.
  const gone = dialog.getByRole('checkbox', { name: /Also the days already gone/ });

  const bringIn = async () => {
    await dialog.locator('input[type="file"]').setInputFiles(file);

    if (first < todayKey()) {
      await expect(gone).not.toBeChecked();
      await gone.check();
    } else {
      await expect(gone).toHaveCount(0);
    }

    await dialog.getByRole('button', { name: 'Place onto the calendar' }).click();
    await expect(dialog.getByRole('status')).toBeVisible({ timeout: 15_000 });
  };

  const standing = async () => {
    const read = await range(first, second);

    return {
      first: read.days.find((day) => day.date === first)?.shifts.filter((entry) => entry.shift_id === shift),
      second: read.days.find((day) => day.date === second)?.shifts.filter((entry) => entry.shift_id === shift),
      dentist: read.events.filter((event) => event.name === 'Dentist').length,
    };
  };

  await bringIn();

  // The date that had it keeps it, clock and all; the other one gets it.
  const once = await standing();

  expect(once.first).toHaveLength(1);
  expect(once.first?.[0]).toMatchObject({ worked: true, actual_start: '09:10', actual_end: '17:40' });
  expect(once.second).toHaveLength(1);
  expect(once.dentist).toBe(1);
  await expect(dialog.getByRole('status')).toContainText('Shifts — added: 1, already there: 1');
  await expect(dialog.getByRole('status')).toContainText('Events — added: 1, already there: 0');

  // The file is put away once it is in: there is no button left to press twice.
  await expect(dialog.getByRole('button', { name: 'Place onto the calendar' })).toHaveCount(0);

  // Chosen again, the same file is taken for a new choice, and read again.
  await bringIn();

  // The same file again changes nothing, and says so.
  expect(await standing()).toEqual(once);

  const said = dialog.getByRole('status');

  await expect(said).toContainText('Shifts — added: 0, already there: 2');
  await expect(said).toContainText('Events — added: 0, already there: 1');
});

test('filling a rota from a day that already has the shift takes nothing off', async ({ page }) => {
  const shift = await template('Cycle', '08:00', '16:00');
  const today = todayKey();

  await apiPost(user.token, '/days/bulk', { dates: [today], shift_id: shift, mode: 'add' });

  await signIn(page, user);
  await openDashboard(page);

  const dialog = await open(page, 'Fill a rota');

  await dialog.locator('select').first().selectOption(`${shift}`);
  await dialog.getByRole('button', { name: 'Fill calendar' }).click();

  // Two on, two off from today: tomorrow is the first date only the fill could have put there.
  const has = async (date: string) => (await dayOn(date))?.shifts.some((entry) => entry.shift_id === shift) ?? false;

  await expect.poll(() => has(fromToday(1)), { timeout: 15_000 }).toBe(true);
  expect(await has(today)).toBe(true);
  expect(await has(fromToday(4))).toBe(true);
  expect(await has(fromToday(2))).toBe(false);
});

test('a spreadsheet of tips leaves a filled day in another month as it was', async ({ page }) => {
  const shift = await template('Evening', '18:00', '02:00');
  const sale = ((await apiPost(user.token, '/sales', { name: 'Cocktail', price: 300, percentage: 10 })) as { id: number }).id;
  const date = monthsBack(6);
  const before = await fillDay(date, shift, sale);

  await signIn(page, user);
  await openDashboard(page);

  const dialog = await open(page, 'Import a spreadsheet');
  const [, month, day] = date.split('-');
  const written = `${day}.${month}.${date.slice(0, 4)}`;
  const already = dialog.locator('p', { hasText: 'Already on your calendar' });

  const choose = (name: string, content: string) =>
    dialog.locator('input[type="file"]').setInputFiles({ name, mimeType: 'text/csv', buffer: Buffer.from(content) });

  // A workbook goes to the same reader as a CSV; one that is not a workbook
  // at all comes back in words, not as the exception that read it.
  await choose('tips.xlsx', 'PK\u0003\u0004 not a workbook');
  await expect(dialog.getByText('The spreadsheet could not be read.', { exact: false })).toBeVisible({ timeout: 15_000 });

  await choose('tips.csv', `Дата;Чаевые\n${written};700\n`);

  // Said before anything is written, and by the server: the page has only
  // this month, and the row falls on a day half a year back.
  await expect(already).toContainText(written, { timeout: 15_000 });

  // «День» is the weekday in this one. The guess takes it for the date, no
  // row has one, and nothing is known yet about the days the file names.
  await choose('week.csv', `День;Когда;Чаевые\nПн;${written};700\n`);
  await expect(dialog.getByText('without a readable date: 1')).toBeVisible({ timeout: 15_000 });
  await expect(already).toHaveCount(0);

  // Pointed at the right column, the server is asked again, and answers for that one.
  await dialog.locator('select').first().selectOption('1');
  await expect(already).toContainText(written, { timeout: 15_000 });

  const write = dialog.getByRole('button', { name: 'Import', exact: true });

  await expect(write).toBeEnabled();
  await write.click();
  await expect(dialog.getByRole('status')).toBeVisible({ timeout: 15_000 });

  const after = await dayOn(date);

  expect(kept(after)).toEqual(kept(before));
  expect(after?.version).toBe(before.version);
  await expect(dialog.getByRole('status')).toContainText('skipped: 1');
});

test('a photographed rota, read in the week view, only adds to days it cannot see', async ({ page }) => {
  const shift = await template('Morning', '07:00', '15:00');
  const other = await template('Night', '22:00', '06:00');
  const sale = ((await apiPost(user.token, '/sales', { name: 'Dessert', price: 150, percentage: 5 })) as { id: number }).id;

  // Outside the week on screen, with money and a note but no shift.
  const bare = fromToday(10);

  await apiPut(user.token, `/days/${bare}`, {
    shifts: [],
    sales: [],
    tips: 300,
    tips_cash: null,
    deductions: 0,
    deduction_reason: null,
    note: 'tips only',
  });

  // Months away, with a whole shift's record on it.
  const taken = monthsBack(5);
  const before = await fillDay(taken, other, sale);

  await page.route('**/shifter/v1/import/schedule', (route) =>
    route.fulfill({
      json: {
        days: [
          { date: taken, name: 'Morning', start: '07:00', end: '15:00' },
          { date: bare, name: 'Morning', start: '07:00', end: '15:00' },
        ],
      },
    }),
  );

  await signIn(page, user);
  await page.addInitScript(() => localStorage.setItem('shifter.settings', JSON.stringify({ view: 'week' })));
  await openDashboard(page);

  const dialog = await open(page, 'Import from a photo');

  await dialog.getByPlaceholder('e.g. Ivanov, or АБ').fill('Probe');
  await dialog.locator('input[type="file"]').setInputFiles({
    name: 'rota.png',
    mimeType: 'image/png',
    buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==', 'base64'),
  });
  await dialog.getByRole('button', { name: 'Read the photo' }).click();

  const apply = dialog.getByRole('button', { name: /^Apply/ });

  await expect(apply).toBeEnabled({ timeout: 15_000 });

  // Neither day is in the week on screen, and the preview knows both anyway.
  await expect(dialog.getByText('day is taken')).toHaveCount(1);
  await expect(dialog.getByText('Has tips, sales or a note — they stay.')).toHaveCount(1);
  await expect(apply).toContainText('1 day');

  await apply.click();

  // One day got the shift; the other had one and was left alone, and both are said.
  await expect(page.getByText('added: 1, already there: 1')).toBeVisible({ timeout: 15_000 });

  // The shift arrives beside the tips and the note, which stay.
  await expect
    .poll(async () => (await dayOn(bare))?.shifts.map((entry) => entry.shift_id), { timeout: 15_000 })
    .toEqual([shift]);
  expect(await dayOn(bare)).toMatchObject({ tips: 300, note: 'tips only' });

  // The day that had a shift is left exactly as it was.
  const after = await dayOn(taken);

  expect(kept(after)).toEqual(kept(before));
  expect(after?.version).toBe(before.version);
});

// Last in the file on purpose. The card is on the dashboard proper, which an
// account gets once it has a place of work, and that page asks for more: this
// way the one account opens it once.
test('a drafted fortnight turned into a plan adds beside the shift that was there', async ({ page }) => {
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

  const shift = await template('Extra', '10:00', '14:00');
  const [tomorrow, after] = [fromToday(1), fromToday(2)];

  // The earliest of the days about to be picked has the shift already: the
  // one the old toggle read as «take them off».
  await apiPost(user.token, '/days/bulk', { dates: [tomorrow], shift_id: shift, mode: 'add' });

  await signIn(page, user);
  await openDashboard(page);

  const card = page.locator('section', { hasText: 'What if I take these shifts' });

  await card.getByRole('button', { name: 'Try it' }).click();
  await card.getByRole('button', { name: 'Extra', exact: true }).click();

  // The fortnight starts tomorrow.
  const fortnight = card.locator('div.grid-cols-7 button');

  await fortnight.nth(0).click();
  await fortnight.nth(1).click();
  await card.getByRole('button', { name: 'Turn into a plan' }).click();
  await expect(card.getByText('Placed as planned shifts — the calendar has them now.')).toBeVisible({ timeout: 15_000 });

  const has = async (date: string) => (await dayOn(date))?.shifts.some((entry) => entry.shift_id === shift) ?? false;

  expect(await has(tomorrow)).toBe(true);
  expect(await has(after)).toBe(true);
});
