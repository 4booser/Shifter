import { Locator, Page, Request, expect, test } from '@playwright/test';

import { E2eUser, apiGet, apiPost, apiPut, openDashboard, registerUser, signIn } from './helpers';

/*
 * Everything on the calendar that changes many days at once, and the undo of
 * each, against days that are already filled in. The page holds the grid it
 * shows, a month or one week, and used to read every other date as an empty
 * day: a fill decided from its first date took a season of worked shifts off,
 * and an undo wrote the empty day back over the real one. Every answer here is
 * read from the API, not from the screen.
 *
 * One account for the file, on purpose: registration is limited per address,
 * and the tests keep out of each other's way by using a template each.
 */

let user: E2eUser;
let sale: number;

test.beforeAll(async () => {
  user = await registerUser();
  sale = ((await apiPost(user.token, '/sales', { name: 'Cocktail', price: 300, percentage: 10 })) as { id: number }).id;
});

// The price of the one account: an account has a bucket of 120 requests that
// refills three a second, and opening the dashboard is some thirty. A pause
// before each test lets the bucket catch up.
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

/** A day of the month two months on: inside «three months ahead», and in no grid on screen, month or week. */
const ahead = (day: number): string => {
  const date = new Date();

  date.setDate(day);
  date.setMonth(date.getMonth() + 2);

  return key(date);
};

/** Days from the Monday of this week. */
const fromMonday = (days: number): string => {
  const date = new Date();

  date.setDate(date.getDate() - ((date.getDay() + 6) % 7) + days);

  return key(date);
};

/** Two dates in the month on screen, on whichever side of today has room, clear of the two days the clock watches. */
const pair = (): [string, string] =>
  new Date().getDate() <= 15 ? [fromToday(2), fromToday(3)] : [fromToday(-3), fromToday(-2)];

/** Off the automatic clock: nothing but the test moves these days. */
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
    auto_clock: false,
  })) as { id: number };

  return shift.id;
};

interface Day {
  date: string;
  version: number;
  tips: number | null;
  tips_cash: number | null;
  tip_pool: number | null;
  fine: number;
  deduction_reason: string | null;
  note: string | null;
  colour: string | null;
  shifts: {
    shift_id: number;
    worked: boolean;
    needs_cover: boolean;
    actual_start: string | null;
    actual_end: string | null;
    revenue: number | null;
    guests: number | null;
    zone: string;
    break_minutes: number;
  }[];
  sales: { sales_id: number; quantity: number }[];
}

const daysIn = async (from: string, to: string): Promise<Map<string, Day>> => {
  const read = (await apiGet(user.token, `/days?from=${from}&to=${to}`)) as { days: Day[] };

  return new Map(read.days.map((day) => [day.date, day]));
};

const dayOn = async (date: string): Promise<Day | undefined> => (await daysIn(date, date)).get(date);

/** A day as a client sends it back whole. */
const payloadOf = (day: Day | undefined) => ({
  shifts: (day?.shifts ?? []).map((entry) => ({
    shift_id: entry.shift_id,
    worked: entry.worked,
    needs_cover: entry.needs_cover,
    actual_start: entry.actual_start,
    actual_end: entry.actual_end,
    break_minutes: entry.break_minutes,
    revenue: entry.revenue,
    guests: entry.guests,
    zone: entry.zone,
  })),
  sales: (day?.sales ?? []).map((entry) => ({ sales_id: entry.sales_id, quantity: entry.quantity })),
  tips: day?.tips ?? null,
  tips_cash: day?.tips_cash ?? null,
  tip_pool: day?.tip_pool ?? null,
  deductions: day?.fine ?? 0,
  deduction_reason: day?.deduction_reason ?? null,
  note: day?.note ?? null,
  colour: day?.colour ?? null,
});

/** A day with everything on it a stroke has ever taken off: the clock, the takings, the covers, the section, a sale, tips and a note. */
const fillDay = async (date: string, shiftId: number, colour: string | null = null): Promise<Day> => {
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
    sales: [{ sales_id: sale, quantity: 3 }],
    tips: 500,
    tips_cash: 200,
    tip_pool: null,
    deductions: 0,
    deduction_reason: null,
    note: 'keep me',
    colour,
  });

  return (await dayOn(date)) as Day;
};

/** A day with money and a note on it and no shift. */
const bareDay = async (date: string, tips: number): Promise<Day> => {
  await apiPut(user.token, `/days/${date}`, { ...payloadOf(undefined), tips, note: 'theirs' });

  return (await dayOn(date)) as Day;
};

/** What of a day none of this has any business changing. */
const kept = (day: Day | undefined) =>
  day === undefined
    ? undefined
    : {
        tips: day.tips,
        tips_cash: day.tips_cash,
        note: day.note,
        colour: day.colour,
        shifts: day.shifts
          .map((entry) => ({
            shift_id: entry.shift_id,
            worked: entry.worked,
            actual_start: entry.actual_start,
            actual_end: entry.actual_end,
            revenue: entry.revenue,
            guests: entry.guests,
            zone: entry.zone,
            break_minutes: entry.break_minutes,
          }))
          .sort((one, two) => one.shift_id - two.shift_id),
        sales: day.sales.map((entry) => ({ sales_id: entry.sales_id, quantity: entry.quantity })),
      };

const shiftsOn = (day: Day | undefined): number[] => (day?.shifts ?? []).map((entry) => entry.shift_id).sort((one, two) => one - two);

/** What the person set up earlier, in this browser: the view, the weekly pattern, the saved colour schemes. */
const settings = (page: Page, value: Record<string, unknown>) =>
  page.addInitScript((stored) => localStorage.setItem('shifter.settings', JSON.stringify(stored)), value);

/** The same template on every day of the week. */
const everyDay = (shiftId: number) => Object.fromEntries([0, 1, 2, 3, 4, 5, 6].map((weekday) => [weekday, shiftId]));

const CORAL = '#FF5C7A';
const TEAL = '#14B8A6';

/** A saved scheme that paints every day of the week one colour. */
const SCHEME = {
  id: 'e2e',
  name: 'Every day',
  kind: 'weekday',
  byWeekday: Object.fromEntries([0, 1, 2, 3, 4, 5, 6].map((weekday) => [weekday, CORAL])),
  cycle: [],
  cycleFrom: fromToday(0),
};

const open = async (page: Page, button: string) => {
  await page.getByRole('button', { name: button, exact: true }).click();

  return page.locator('dialog[open]');
};

/**
 * Does something on the page and waits until the page has finished with it:
 * the server has been asked at least once since, and nothing has been on its
 * way for a moment. Most of what is checked here is that a day was left alone,
 * and that can only be read once the page has stopped writing.
 */
const acted = async (page: Page, act: () => Promise<unknown>): Promise<void> => {
  let flying = 0;
  let asked = false;
  let quietSince = Date.now();

  const ours = (request: Request) => request.url().includes('/shifter/v1/');

  const started = (request: Request) => {
    if (!ours(request)) return;

    flying += 1;
    asked = true;
  };

  const ended = (request: Request) => {
    if (!ours(request)) return;

    flying = Math.max(0, flying - 1);
    quietSince = Date.now();
  };

  page.on('request', started);
  page.on('requestfinished', ended);
  page.on('requestfailed', ended);

  try {
    await act();
    await expect.poll(() => asked && flying === 0 && Date.now() - quietSince > 1_000, { timeout: 30_000 }).toBe(true);
  } finally {
    page.off('request', started);
    page.off('requestfinished', ended);
    page.off('requestfailed', ended);
  }
};

const fillPattern = async (page: Page) => {
  const dialog = await open(page, 'Weekly pattern');

  await dialog.getByRole('button', { name: 'Months ahead' }).click();
  await expect(dialog.getByRole('button', { name: 'Fill', exact: true })).toBeEnabled();
  // Something is always sent: the fill reads what is there before it adds.
  await acted(page, () =>
    Promise.all([
      page.waitForResponse((response) => response.url().includes('/shifter/v1/days?')),
      dialog.getByRole('button', { name: 'Fill', exact: true }).click(),
    ]),
  );
};

const undo = (page: Page) => acted(page, () => page.getByRole('button', { name: 'Undo', exact: true }).click());

/** Picks a shift up by its chip and drops it on another day, the way a mouse does. */
type BoundingBox = NonNullable<Awaited<ReturnType<Locator['boundingBox']>>>;

/** The boxes, once three readings a quarter of a second apart agree: the page has stopped moving under them. */
const settled = async (...locators: Locator[]): Promise<BoundingBox[]> => {
  const read = async () => JSON.stringify(await Promise.all(locators.map((locator) => locator.boundingBox())));
  let last = await read();
  let still = 0;

  for (let attempt = 0; attempt < 60 && still < 2; attempt += 1) {
    await new Promise((resolve) => setTimeout(resolve, 250));

    const now = await read();

    still = now === last ? still + 1 : 0;
    last = now;
  }

  const boxes = JSON.parse(last) as (BoundingBox | null)[];

  if (still < 2 || boxes.some((box) => box === null)) throw new Error('the two days never stood still on screen');

  return boxes as BoundingBox[];
};

const carry = async (page: Page, from: string, to: string, name: string): Promise<void> => {
  const chip = page.locator(`[data-day="${from}"]`).getByText(name, { exact: true });
  const target = page.locator(`[data-day="${to}"]`);

  await expect(chip).toBeVisible({ timeout: 10_000 });
  await target.scrollIntoViewIfNeeded();

  // Blocks above the grid arrive after it — the note about worked days with
  // no tips, for one — and push it down. Measured before that, the press lands
  // on the day rather than the shift, and opens the day instead of carrying.
  const [start, end] = await settled(chip, target);

  const [x, y] = [start.x + start.width / 2, start.y + start.height / 2];

  await page.mouse.move(x, y);
  await page.mouse.down();
  // A few pixels commit the carry; the rest of the way tells the grid where it is going.
  await page.mouse.move(x + 12, y + 12, { steps: 3 });
  await page.mouse.move(end.x + end.width / 2, end.y + end.height / 2, { steps: 12 });
  await page.mouse.up();
};

for (const view of ['month', 'week'] as const) {
  test(`a weekly pattern filled months ahead and undone leaves days outside the ${view} on screen as they were`, async ({ page }) => {
    const pattern = await template(`Pattern ${view}`, '09:00', '17:00');
    const other = await template(`Other ${view}`, '18:00', '02:00');

    // A week on is in the month on screen and outside the week; two months on is outside both.
    const [near, far, had] = [fromToday(8), ahead(15), ahead(16)];

    await fillDay(near, other);
    await fillDay(far, other);
    // This one has the pattern's own shift already, worked and written up:
    // the fill has nothing to add there, and its undo nothing to take.
    await fillDay(had, pattern);

    const before = await daysIn(near, had);

    await signIn(page, user);
    await settings(page, { view, weekdayShifts: everyDay(pattern) });
    await openDashboard(page);

    await fillPattern(page);

    // It went on beside what was there, and onto a day that had nothing.
    const filled = await daysIn(fromToday(1), had);

    expect(shiftsOn(filled.get(near))).toEqual([other, pattern].sort((one, two) => one - two));
    expect(shiftsOn(filled.get(far))).toEqual([other, pattern].sort((one, two) => one - two));
    expect(shiftsOn(filled.get(fromToday(1)))).toContain(pattern);

    await undo(page);

    const after = await daysIn(fromToday(1), had);

    for (const date of [near, far, had]) expect(kept(after.get(date)), date).toEqual(kept(before.get(date)));

    // Never written at all: neither step had anything to do there.
    expect(after.get(had)?.version).toBe(before.get(had)?.version);
    expect(shiftsOn(after.get(fromToday(1)))).not.toContain(pattern);
  });
}

test('filling the same weekly pattern a second time takes nothing off', async ({ page }) => {
  const pattern = await template('Twice', '09:00', '17:00');

  // Worked and written up, on a date the pattern covers.
  const stood = fromToday(2);
  const before = await fillDay(stood, pattern);

  await signIn(page, user);
  await settings(page, { weekdayShifts: everyDay(pattern) });
  await openDashboard(page);

  const standing = async () =>
    [...(await daysIn(fromToday(0), ahead(16))).values()]
      .filter((day) => day.shifts.some((entry) => entry.shift_id === pattern))
      .map((day) => day.date);

  await fillPattern(page);

  const once = await standing();

  expect(once).toContain(fromToday(1));
  expect(once).toContain(ahead(15));

  // The first date has the shift now, and the page shows it: what the old
  // toggle read as «take them all off».
  await fillPattern(page);

  expect(await standing()).toEqual(once);
  expect(kept(await dayOn(stood))).toEqual(kept(before));
});

for (const view of ['month', 'week'] as const) {
  test(`a colour scheme laid months ahead and undone leaves days outside the ${view} on screen as they were`, async ({ page }) => {
    const shift = await template(`Coloured ${view}`, '18:00', '02:00');

    // A week on is in the month on screen and outside the week; two months on is outside both.
    const [near, far] = [fromToday(8), ahead(15)];

    // One with a colour of its own to go back to, one with none.
    await fillDay(near, shift, TEAL);
    await fillDay(far, shift);

    const before = await daysIn(near, far);

    await signIn(page, user);
    await settings(page, { view, colourSchemes: [SCHEME] });
    await openDashboard(page);

    const dialog = await open(page, 'Colour schemes');

    await dialog.getByRole('button', { name: 'Every day' }).click();
    await dialog.getByRole('button', { name: 'Months ahead' }).click();
    await acted(page, () => dialog.getByRole('button', { name: 'Colour the calendar' }).click());

    // The colour, and nothing else of the day.
    const painted = await daysIn(fromToday(1), far);

    for (const date of [near, far]) {
      expect(kept(painted.get(date)), date).toEqual({ ...kept(before.get(date)), colour: CORAL });
    }

    expect(painted.get(fromToday(1))?.colour).toBe(CORAL);

    await undo(page);

    const after = await daysIn(fromToday(1), far);

    for (const date of [near, far]) expect(kept(after.get(date)), date).toEqual(kept(before.get(date)));

    expect(after.get(fromToday(1))?.colour ?? null).toBeNull();
  });
}

test('«Repeat last week» in the week view copies the week before and takes nothing off this one', async ({ page }) => {
  const early = await template('Early', '07:00', '15:00');
  const late = await template('Late', '15:00', '23:00');

  // Last week: early on Monday and Wednesday, late on Friday.
  await apiPost(user.token, '/days/bulk', { dates: [fromMonday(-7), fromMonday(-5)], shift_id: early, mode: 'add' });
  await apiPost(user.token, '/days/bulk', { dates: [fromMonday(-3)], shift_id: late, mode: 'add' });

  // This Monday has the early shift already, worked and written up: the one
  // the old toggle read as «take the week off».
  const before = await fillDay(fromMonday(0), early);

  await signIn(page, user);
  await settings(page, { view: 'week' });
  await openDashboard(page);

  // The week before is not on screen, and was never read by this page.
  await acted(page, () => page.getByRole('button', { name: 'Repeat last week', exact: true }).click());

  const week = await daysIn(fromMonday(0), fromMonday(6));
  const mine = (date: string) => shiftsOn(week.get(date)).filter((id) => id === early || id === late);

  expect(mine(fromMonday(2))).toEqual([early]);
  expect(mine(fromMonday(4))).toEqual([late]);
  expect(mine(fromMonday(1))).toEqual([]);
  expect(kept(week.get(fromMonday(0)))).toEqual(kept(before));
  await expect(page.getByText('The week before this one has no shifts to copy.')).toHaveCount(0);
});

test('a worked shift carried to another day keeps its record, and the day keeps what another device typed', async ({ page }) => {
  const shift = await template('Carried', '18:00', '02:00');
  const [from, to] = pair();
  const source = await fillDay(from, shift);
  const target = await bareDay(to, 300);

  await signIn(page, user);
  await openDashboard(page);
  await expect(page.locator(`[data-day="${from}"]`).getByText('Carried', { exact: true })).toBeVisible({ timeout: 10_000 });

  // Another device adds to the day after this page has read it.
  await apiPut(user.token, `/days/${to}`, { ...payloadOf(target), tips: 900, version: target.version });

  await acted(page, () => carry(page, from, to, 'Carried'));

  // The clock, the takings, the covers and the section went with it, onto the day as the other device left it.
  expect(kept(await dayOn(to))).toEqual({
    ...kept(target),
    tips: 900,
    shifts: kept(source)?.shifts,
  });
  expect(kept(await dayOn(from))).toEqual({ ...kept(source), shifts: [] });
});

test('a day that keeps changing while a shift is carried onto it is asked about, not written over', async ({ page }) => {
  const shift = await template('Raced', '18:00', '02:00');
  const [from, to] = pair();
  const source = await fillDay(from, shift);

  await bareDay(to, 300);

  await signIn(page, user);
  await openDashboard(page);

  // Another device saves the day every time this page is about to: each
  // write from here arrives on a version that has just gone.
  let tips = 1000;

  await page.route(`**/shifter/v1/days/${to}`, async (route) => {
    if (route.request().method() === 'PUT') {
      const standing = await dayOn(to);

      tips += 1;
      await apiPut(user.token, `/days/${to}`, { ...payloadOf(standing), tips, version: standing?.version ?? 0 });
    }

    await route.continue();
  });

  await carry(page, from, to, 'Raced');

  await expect(page.getByText('This day was changed on another device')).toBeVisible({ timeout: 20_000 });

  // What the other device wrote stands, and the shift has not left the day it was on.
  const standing = await dayOn(to);

  expect(standing?.tips).toBe(tips);
  expect(standing?.note).toBe('theirs');
  expect(kept(await dayOn(from))).toEqual(kept(source));
});
