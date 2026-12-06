import { Page, expect, test } from '@playwright/test';

import { someAddress } from './helpers';

/*
 * The sign-up form itself. Every other spec makes its account through the API
 * (helpers.ts), so the page a newcomer actually fills in was never opened by
 * any of them.
 */
test('a person signs up through the form, lands on the calendar, signs out and back in', async ({ page }) => {
  // Sign-ups and sign-ins are counted per address; this browser is somebody new.
  await page.setExtraHTTPHeaders({ 'X-Forwarded-For': someAddress() });

  // The tour for newcomers would start over the calendar and take the click
  // meant for the account menu; it is not what this spec is about.
  await page.addInitScript(() => localStorage.setItem('shifter.tour.v1', 'seen'));

  const login = `e2f-${Date.now().toString(36)}`;
  const password = 'e2e-password-12345';

  await page.goto('/register');
  await page.locator('input[autocomplete="given-name"]').fill('Form');
  await page.locator('input[autocomplete="username"]').fill(login);
  await page.locator('input[autocomplete="new-password"]').fill(password);
  await page.getByRole('button', { name: 'Create account' }).click();

  await page.waitForURL('**/dashboard', { timeout: 15_000 });
  await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });

  // Out through the account menu, and the calendar no longer opens.
  await page.getByRole('button', { name: 'Account' }).click();
  await page.getByRole('button', { name: 'Sign out' }).click();
  await page.waitForURL('**/login**', { timeout: 15_000 });
  expect(await page.evaluate(() => localStorage.getItem('shifter.session'))).toBeNull();

  // The account the form made is a real one: the same login and password let
  // the person back in.
  await page.locator('input[autocomplete="username"]').fill(login);
  await page.locator('input[type="password"]').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await page.waitForURL('**/dashboard', { timeout: 15_000 });
  await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
});

test('the form says a login is taken, in its own words, and stays on the form', async ({ context }) => {
  await context.setExtraHTTPHeaders({ 'X-Forwarded-For': someAddress() });

  const login = `e2t-${Date.now().toString(36)}`;
  const signUp = async (page: Page) => {
    await page.goto('/register');
    await page.locator('input[autocomplete="given-name"]').fill('Form');
    await page.locator('input[autocomplete="username"]').fill(login);
    await page.locator('input[autocomplete="new-password"]').fill('e2e-password-12345');
    await page.getByRole('button', { name: 'Create account' }).click();
  };

  const first = await context.newPage();

  await signUp(first);
  await first.waitForURL('**/dashboard', { timeout: 15_000 });

  // Somebody else at the same browser, with nobody signed in, after the same
  // login. The calendar is closed before its session goes: left open, it
  // would send itself to the login form in the middle of the next page.
  await first.evaluate(() => localStorage.removeItem('shifter.session'));

  const second = await context.newPage();

  await first.close();
  await signUp(second);

  await expect(second.getByText('This login is taken. Choose another, or sign in.')).toBeVisible({ timeout: 10_000 });
  await expect(second).toHaveURL(/\/register/);
});
