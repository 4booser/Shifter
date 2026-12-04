import { expect, test } from '@playwright/test';

import { apiPut, createShiftTemplate, registerUser, signIn, todayKey } from './helpers';

test('the monthly report renders the ledger for a worked day', async ({ page }) => {
  const user = await registerUser();
  const templateId = await createShiftTemplate(user.token);

  // A worked day straight through the API; the report only reads. Through the
  // helper, so a refused save fails here rather than as an empty report.
  await apiPut(user.token, `/days/${todayKey()}`, {
    shifts: [{ shift_id: templateId, worked: true, needs_cover: false }],
    sales: [],
    tips: 120,
    tips_cash: null,
    deductions: null,
    note: null,
    colour: null,
  });

  await signIn(page, user);
  await page.goto('/report');

  await expect(page.getByRole('heading', { name: 'Monthly report' })).toBeVisible({ timeout: 15_000 });
  await expect(page.getByText('Day by day')).toBeVisible({ timeout: 15_000 });

  // The day's own line: eight paid hours at 100 an hour plus the 120 in tips,
  // and no other digit in the cell.
  const row = page.locator(`tr[data-date="${todayKey()}"]`);

  await expect(row.locator('[data-cell="earned"]')).toHaveText(/^\D*920\D*$/);
});
