import { expect, test } from '@playwright/test';

import { apiGet, apiPost, apiPut, createShiftTemplate, registerUser, signIn, todayKey } from './helpers';

interface Team {
  id: number;
  invite_code: string | null;
}

/** A planned shift of the person's own template, today: still ahead, so a swap can be made of it. */
async function planToday(token: string): Promise<void> {
  const shift = await createShiftTemplate(token, { autoClock: false });

  await apiPut(token, `/days/${todayKey()}`, {
    shifts: [
      {
        shift_id: shift,
        worked: false,
        needs_cover: false,
        actual_start: null,
        actual_end: null,
        break_minutes: null,
      },
    ],
    sales: [],
    tips: 0,
    tips_cash: 0,
    deductions: 0,
    deduction_reason: null,
    note: null,
  });
}

test('the shifts just offered in a swap are not offered again', async ({ page }) => {
  const owner = await registerUser();
  const colleague = await registerUser();

  const team = (await apiPost(owner.token, '/teams', { name: 'Swap Crew' })) as Team;

  await apiPost(colleague.token, '/teams/join', { invite_code: team.invite_code, display_name: 'Oleh' });
  await planToday(owner.token);
  await planToday(colleague.token);

  await signIn(page, owner);
  await page.goto('/schedule');

  await page.getByRole('button', { name: 'Offer a swap' }).click();
  await page.getByLabel('I give').selectOption({ index: 1 });
  await page.getByLabel('I take').selectOption({ index: 1 });
  await page.getByRole('button', { name: 'Send the offer' }).click();
  await expect(page.getByText('Offer sent')).toBeVisible();

  // Both shifts are held by that offer now, and the server would refuse
  // either of them: the form has nothing left to make a second one of.
  await page.getByRole('button', { name: 'Offer a swap' }).click();
  await expect(page.getByText('You have nothing planned ahead to trade.')).toBeVisible();
  await expect(page.getByText('Nobody else has a shift ahead in this window.')).toBeVisible();
});

test('a link to one team’s rota opens that team', async ({ page }) => {
  const owner = await registerUser();

  await apiPost(owner.token, '/teams', { name: 'Bar Crew' });
  await apiPost(owner.token, '/teams', { name: 'Cafe Crew' });

  // Whichever of the two the page would not open by itself.
  const teams = (await apiGet(owner.token, '/teams')) as Team[];
  const named = teams[1].id;

  await signIn(page, owner);
  await page.goto('/schedule');
  await expect(page.getByLabel('Team', { exact: true })).toHaveValue(String(teams[0].id));

  await page.goto(`/schedule?team=${named}`);
  await expect(page.getByLabel('Team', { exact: true })).toHaveValue(String(named));
});
