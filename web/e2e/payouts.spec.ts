import { expect, test } from '@playwright/test';

import { apiGet, registerUser, signIn, todayKey } from './helpers';

/*
 * A payment recorded on the payouts page, found there, and taken off again.
 * The deploy gate only ever opened /payouts to see the amounts hide
 * (eye.spec.ts); nothing ever wrote to the ledger through it.
 */
test('a payment is recorded on the payouts page, shows in the ledger, and is removed', async ({ page }) => {
  const user = await registerUser();
  const today = todayKey();
  const stored = async () => {
    // Wide enough for any period the form could default to.
    const year = Number(today.slice(0, 4));
    const rows = (await apiGet(user.token, `/payouts?from=${year - 1}-01-01&to=${year + 1}-12-31`)) as {
      amount: number;
      note: string | null;
    }[];

    return rows.map((row) => ({ amount: row.amount, note: row.note }));
  };

  await signIn(page, user);
  await page.goto('/payouts');
  await expect(page.getByRole('heading', { name: 'Payouts', level: 1 })).toBeVisible({ timeout: 15_000 });

  await page.getByRole('button', { name: 'Record a payment' }).first().click();

  const dialog = page.getByRole('dialog');

  await expect(dialog).toBeVisible();
  await dialog.getByLabel('Amount received').fill('4200');
  await dialog.getByLabel('Note', { exact: true }).fill('the envelope on Friday');
  await dialog.getByRole('button', { name: 'Record payment' }).click();
  await expect(dialog).toBeHidden({ timeout: 10_000 });

  await expect.poll(stored).toEqual([{ amount: 4200, note: 'the envelope on Friday' }]);

  // In the ledger on the page, which reads it back from the server.
  await page.getByRole('button', { name: /Recorded payments/ }).click();

  const row = page.locator('div').filter({ hasText: 'the envelope on Friday' }).filter({
    has: page.getByRole('button', { name: 'Remove this payment' }),
  });

  await expect(row.last()).toBeVisible();
  await expect(row.last()).toContainText('4,200');

  await row.last().getByRole('button', { name: 'Remove this payment' }).click();

  await expect(page.getByText('the envelope on Friday')).toHaveCount(0, { timeout: 10_000 });
  await expect(page.getByText('Nothing recorded in this stretch.')).toBeVisible();
  await expect.poll(stored).toEqual([]);
});
