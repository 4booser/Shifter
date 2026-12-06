import { expect, test, type Page } from '@playwright/test';

import { apiGet, apiPost, registerUser, signIn } from './helpers';

/** Each page and the name its tab should carry, signed in. */
const SIGNED_IN: [string, RegExp][] = [
  ['/dashboard', /^Calendar — Shifter$/],
  ['/schedule', /^Schedule — Shifter$/],
  ['/gigs', /^Gigs — Shifter$/],
  ['/payouts', /^Payouts — Shifter$/],
  ['/bank', /^Bank — Shifter$/],
  ['/stats', /^Statistics — Shifter$/],
  ['/assistant', /^Assistant — Shifter$/],
  ['/wrapped', /^Your year — Shifter$/],
  ['/cv', /^Your record · .+ — Shifter$/],
  ['/account', /^Account — Shifter$/],
  ['/roster', /^Schedule by link — Shifter$/],
  ['/webhooks', /^Webhooks — Shifter$/],
  ['/whats-new', /^What’s new — Shifter$/],
  ['/compare', /^.+ — Shifter$/],
  ['/report', /^Monthly report · .+ — Shifter$/],
];

/** And signed out. */
const SIGNED_OUT: [string, RegExp][] = [
  ['/login', /^Sign in — Shifter$/],
  ['/register', /^Create an account — Shifter$/],
  ['/reset', /^Password recovery — Shifter$/],
  ['/status', /^.+ — Shifter$/],
  ['/roadmap', /^.+ — Shifter$/],
  // The landing links here, and only somebody signed out ever sees the landing.
  ['/whats-new', /^What’s new — Shifter$/],
];

/** The page's one top heading, once the page has drawn past its loading state. */
async function oneHeading(page: Page): Promise<void> {
  await expect(page.locator('h1').first()).toBeVisible({ timeout: 15_000 });
  await expect(page.locator('h1')).toHaveCount(1);
}

test('signed in, every page names its tab and has one top heading', async ({ page }) => {
  const user = await registerUser();

  await signIn(page, user);

  const seen = new Set<string>();

  for (const [path, title] of SIGNED_IN) {
    await page.goto(path);
    await expect(page, path).toHaveTitle(title, { timeout: 15_000 });
    await oneHeading(page);

    const name = await page.title();

    expect(seen.has(name), `${path} shares its title «${name}»`).toBe(false);
    seen.add(name);
  }
});

test('signed out, the same', async ({ page }) => {
  for (const [path, title] of SIGNED_OUT) {
    await page.goto(path);
    await expect(page, path).toHaveTitle(title, { timeout: 15_000 });
    await oneHeading(page);
  }
});

test('moving between pages without a reload renames the tab each time', async ({ page }) => {
  const user = await registerUser();

  await page.setViewportSize({ width: 1280, height: 900 });
  await signIn(page, user);
  await page.goto('/dashboard');
  await expect(page).toHaveTitle(/^Calendar — Shifter$/, { timeout: 15_000 });

  // A loaded page keeps its scripts across a soft navigation; a hard one
  // would lose this mark, and the test would be checking reloads instead.
  await page.evaluate(() => Object.assign(window, { stillHere: true }));

  for (const [label, title] of [
    ['Account', /^Account — Shifter$/],
    ['Webhooks', /^Webhooks — Shifter$/],
    ['What’s new', /^What’s new — Shifter$/],
  ] as const) {
    await page.getByRole('button', { name: 'Account', exact: true }).click();
    await page.getByRole('link', { name: label, exact: true }).click();
    await expect(page).toHaveTitle(title);
    await oneHeading(page);
  }

  expect(await page.evaluate(() => (window as { stillHere?: boolean }).stillHere)).toBe(true);
});

test('a choice of period says which option is chosen, not only shows it', async ({ page }) => {
  const user = await registerUser();

  await signIn(page, user);
  await page.goto('/stats');

  const period = page.getByRole('group', { name: 'Period' }).first();

  await expect(period).toBeVisible({ timeout: 15_000 });
  expect(await period.ariaSnapshot()).toContain('[pressed]');
});

test('the planner asks in dialogs that have a name and close on Escape', async ({ page }) => {
  const owner = await registerUser();
  const member = await registerUser();

  await apiPost(owner.token, '/teams', { name: 'M4B Crew' });

  const teams = (await apiGet(owner.token, '/teams')) as { invite_code: string }[];

  await apiPost(member.token, '/teams/join', { invite_code: teams[0].invite_code, display_name: 'Member' });

  await signIn(page, owner);
  await page.goto('/schedule');
  await page.getByRole('button', { name: 'Planning' }).click();

  const cell = page.locator('td.group').nth(13);

  await cell.hover();
  await cell.getByRole('button', { name: 'Add a shift here' }).click();

  const editing = page.getByRole('dialog', { name: /^Member · \d\d\.\d\d$/ });

  await expect(editing).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(editing).toBeHidden();

  // Closed by its own button the dialog is unmounted rather than closed, and
  // focus still has to go back to the cell that opened it, not to the page.
  const opener = cell.getByRole('button', { name: 'Add a shift here' });

  await cell.hover();
  await opener.click();
  await expect(editing).toBeVisible();
  await editing.getByRole('button', { name: 'Close' }).click();
  await expect(editing).toBeHidden();
  await expect(opener).toBeFocused();
});
