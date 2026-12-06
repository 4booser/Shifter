import { Locator, Page, expect, test } from '@playwright/test';

import { apiGet, registerUser, signIn } from './helpers';

/*
 * The team's month, written the way an owner writes it, and read by somebody
 * with no account through the link. Every layer underneath has tests of its
 * own — the server over HTTP, the save queue against stand-ins, the page's
 * parts rendered to strings — but the page and its saves had never run
 * together in a browser.
 */

interface Month {
  positions: { name: string; hours: { mode: string } }[];
  people: { id: number; name: string; position: string | null }[];
  shifts: { person_id: number; date: string; start_time: string | null; end_time: string | null }[];
  venue_hours: unknown[];
  share_slug: string | null;
}

/** Next month as yyyy-MM, in the browser's own reckoning: a whole month ahead, so filling it never depends on what day today is. */
function nextMonth(): string {
  const now = new Date();
  const next = new Date(now.getFullYear(), now.getMonth() + 1, 1);

  return `${next.getFullYear()}-${`${next.getMonth() + 1}`.padStart(2, '0')}`;
}

function daysIn(month: string): number {
  const [year, number] = month.split('-').map(Number) as [number, number];

  return new Date(year, number, 0).getDate();
}

/** Adds somebody through the open person form, with the position and days already picked in it. */
async function addPerson(dialog: Locator, name: string): Promise<void> {
  await dialog.getByLabel('First name').fill(name);
  await dialog.locator('form').getByRole('button', { name: 'Add', exact: true }).last().click();
  // The form stays open for the next name and empties the box once this one is in.
  await expect(dialog.getByLabel('First name')).toHaveValue('');
}

async function saved(page: Page): Promise<void> {
  await expect(page.getByRole('status').filter({ hasText: /^Saved$/ })).toBeVisible({ timeout: 10_000 });
}

test('an owner writes a month and the link shows it to somebody with no account', async ({ page, browser }) => {
  test.setTimeout(90_000);

  const owner = await registerUser();
  const month = nextMonth();
  const read = async (id: number) => (await apiGet(owner.token, `/rosters/${id}/month/${month}?bare=1`)) as Month;

  await signIn(page, owner);
  await page.goto('/roster');

  // A roster, named.
  await page.getByRole('button', { name: 'Make a schedule' }).click();

  const dialog = page.getByRole('dialog');

  await dialog.getByPlaceholder('Our bar').fill('Bar on the corner');
  await dialog.getByRole('button', { name: 'Create' }).click();
  await expect(page.getByText('Who works here?')).toBeVisible({ timeout: 10_000 });

  const rosters = (await apiGet(owner.token, '/rosters')) as { id: number }[];

  expect(rosters).toHaveLength(1);

  const id = rosters[0]!.id;

  // The venue's hours: every day, noon to midnight, as offered.
  await page.getByRole('button', { name: 'Opening hours' }).click();
  await dialog.getByRole('button', { name: 'Set opening hours' }).click();
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await expect.poll(async () => (await read(id)).venue_hours.length).toBe(7);

  // A position that works the venue's hours, in the same settings.
  await dialog.getByRole('button', { name: 'Positions', exact: true }).click();
  await dialog.getByRole('button', { name: 'Add a position to the schedule' }).click();
  await dialog.getByPlaceholder('Bartender, hookah master, admin').fill('Barista');
  await dialog.getByRole('radio', { name: /Opening to closing/ }).check();
  await dialog.getByRole('button', { name: 'Save', exact: true }).click();
  await expect.poll(async () => (await read(id)).positions.map((one) => [one.name, one.hours.mode])).toEqual([['Barista', 'venue']]);
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();

  // Two people in that position, working every day of the week.
  await page.getByRole('button', { name: 'Add a person' }).click();
  await dialog.getByRole('button', { name: 'Barista' }).click();
  await expect(dialog.getByRole('button', { name: 'Barista' })).toHaveAttribute('aria-pressed', 'true');

  await dialog.getByRole('button', { name: 'Days of the week' }).click();

  for (const day of ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun']) {
    await dialog.getByRole('button', { name: day, exact: true }).click();
  }

  await addPerson(dialog, 'Olya');
  await addPerson(dialog, 'Taras');
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();

  const people = (await read(id)).people;

  expect(people.map((person) => [person.name, person.position])).toEqual([
    ['Olya', 'Barista'],
    ['Taras', 'Barista'],
  ]);

  // Next month, filled from their days in one press.
  await page.getByRole('button', { name: 'Next' }).click();
  await expect(page.getByRole('heading', { name: new RegExp(`^\\w+ ${month.slice(0, 4)}$`), level: 1 })).toBeVisible();
  await page.getByRole('button', { name: 'Fill the month' }).click();

  // Both of them on every day: the venue is open all week.
  await expect.poll(async () => (await read(id)).shifts.length, { timeout: 10_000 }).toBe(2 * daysIn(month));

  const filled = (await read(id)).shifts;

  // Every one at the venue's hours, and the table on screen says so.
  expect(new Set(filled.map((shift) => `${shift.start_time}-${shift.end_time}`))).toEqual(new Set(['12:00-00:00']));

  const first = `${month}-01`;
  const olya = people[0]!.id;
  const cell = page.getByRole('button', { name: new RegExp(`^Olya, .*: `) }).first();

  await expect(cell).toHaveAccessibleName(/: 12-24$/);

  // One cell changed by hand: Olya's first day, cleared. The page shows it
  // at once and saves it behind the owner's back.
  await cell.click({ button: 'right' });
  await dialog.getByRole('button', { name: 'Clear' }).click();
  await page.keyboard.press('Escape');
  await expect(cell).toHaveAccessibleName(/day off$/);

  await expect
    .poll(async () => (await read(id)).shifts.some((shift) => shift.person_id === olya && shift.date === first))
    .toBe(false);

  // And once it has landed, the save line says so.
  await saved(page);

  const kept = (await read(id)).shifts.length;

  expect(kept).toBe(filled.length - 1);

  // The link, turned on.
  await page.getByRole('button', { name: 'Share' }).click();
  await dialog.getByRole('button', { name: 'Turn on the link' }).click();

  const link = await dialog.getByRole('textbox', { name: 'The link' }).inputValue();

  expect(link).toMatch(/\/r\/[A-Za-z0-9_-]{12}$/);
  expect((await read(id)).share_slug).toBe(link.split('/r/')[1]);

  // Somebody with no account, in a browser of their own.
  const stranger = await browser.newContext();
  const outside = await stranger.newPage();

  await outside.goto(`${link}?month=${month}`);
  await expect(outside.getByRole('heading', { name: 'Bar on the corner', level: 1 })).toBeVisible();
  await expect(outside.locator('.venue')).toContainText('12:00–00:00');

  // The same shifts as the owner's: one entry per shift, Olya off on the
  // first and Taras on.
  await expect(outside.locator('.days li.person')).toHaveCount(kept);

  const firstDay = outside.locator('.days .day').first();

  await expect(firstDay.locator('li.person')).toHaveText([/Taras/]);
  await expect(outside.locator('.days li.person', { hasText: 'Olya' })).toHaveCount(daysIn(month) - 1);

  await stranger.close();
});
