import { expect, test } from '@playwright/test';

import { apiPost, registerUser, signIn } from './helpers';

test('deleting a place asks in the page’s own dialog, starts on keeping it, and answers to the keyboard', async ({ page }) => {
  const user = await registerUser();

  const place = (await apiPost(user.token, '/locations', {
    name: 'Pub',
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
  })) as { id: number };

  // A shift at the place: the server will refuse to delete it while it does.
  await apiPost(user.token, '/shifts', {
    name: 'Bar',
    symbol: '🍸',
    location_id: place.id,
    colour: null,
    start_time: '11:00',
    end_time: '19:00',
    salary_period: 'hour',
    salary_amount: 100,
    break_minutes: 0,
  });

  // The browser's own dialog would answer itself in a headless run and pass
  // unseen; any that opens fails the test instead.
  page.on('dialog', (dialog) => {
    throw new Error(`the browser was asked: ${dialog.message()}`);
  });

  await signIn(page, user);
  await page.addInitScript(() => {
    localStorage.setItem('shifter.settings', JSON.stringify({ theme: 'light', language: 'ru' }));
  });

  await page.goto('/dashboard');

  const row = page.locator('li', { hasText: 'Pub' }).first();
  const question = page.getByRole('dialog', { name: 'Удалить: Pub' });

  await expect(row).toBeVisible({ timeout: 15_000 });

  // Enter out of habit keeps the place: the focus starts on «Отмена».
  await row.hover();
  await row.getByRole('button', { name: 'Удалить' }).click();
  await expect(question).toBeVisible();
  await expect(question.getByRole('button', { name: 'Отмена' })).toBeFocused();
  await expect(question).toContainText('Удалить? Это необратимо.');

  await page.keyboard.press('Enter');
  await expect(question).toBeHidden();
  await expect(row).toBeVisible();

  // Asked again and answered: the server says the shift holds the place, and
  // the second question counts it, in words, with the archive on offer.
  await row.hover();
  await row.getByRole('button', { name: 'Удалить' }).click();
  await question.getByRole('button', { name: 'Удалить', exact: true }).click();

  await expect(question.getByRole('button', { name: 'Открепить и удалить' })).toBeVisible();
  await expect(question.getByRole('button', { name: 'В архив' })).toBeVisible();
  await expect(question).toContainText('1 смена');
  await expect(question.getByRole('button', { name: 'Отмена' })).toBeFocused();

  // Escape leaves it as it was.
  await page.keyboard.press('Escape');
  await expect(question).toBeHidden();
  await expect(row).toBeVisible();
});
