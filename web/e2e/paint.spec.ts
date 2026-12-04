import { expect, test } from '@playwright/test';

import { createShiftTemplate, openDashboard, registerUser, signIn, todayKey } from './helpers';

test('picking a shift and clicking a day paints it and the money follows', async ({ page }) => {
  const user = await registerUser();

  await createShiftTemplate(user.token, { autoClock: false });
  await signIn(page, user);
  await openDashboard(page);

  // Nothing worked yet: the figure the paint has to move.
  const earned = page.getByTestId('summary-earned');

  await expect(earned).toHaveText(/^\D*0\D*$/, { timeout: 15_000 });

  // Arm the brush from the sidebar, then paint today.
  await page.getByRole('button', { name: /Bar/ }).first().click();
  await expect(page.getByText('Placing', { exact: false })).toBeVisible();

  // A real click: pointerdown lands on the cell, pointerup bubbles to the
  // grid's handler — synthetic events dispatched at body never reach it.
  await page.locator(`[data-day="${todayKey()}"]`).click();

  const today = page.locator(`[data-day="${todayKey()}"]`);

  // The chip lands in the cell, and the sidebar's summary catches up: eight
  // hours at 100 an hour, today counted as worked, and no other digit in it.
  await expect(today.getByText('Bar')).toBeVisible({ timeout: 10_000 });
  await expect(earned).toHaveText(/^\D*800\D*$/, { timeout: 10_000 });
});
