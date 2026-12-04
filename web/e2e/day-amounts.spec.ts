import { expect, test } from '@playwright/test';

import { createShiftTemplate, openDashboard, registerUser, signIn, todayKey } from './helpers';

/**
 * A figure the server refuses is said under the box it was typed in, on a
 * phone as on a desk, and never sent. It used to go out, come back refused,
 * and be shown in an alert a screen above the box; «Try again» sent the very
 * same figure.
 */
for (const width of [390, 1280]) {
  test(`a figure past the bound is said beside its box and not sent at ${width}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 844 });

    const user = await registerUser();

    await createShiftTemplate(user.token, { autoClock: false });
    await signIn(page, user);
    await openDashboard(page);

    let puts = 0;

    page.on('request', (request) => {
      if (request.method() === 'PUT' && request.url().includes('/days/')) puts += 1;
    });

    await page.locator(`[data-day="${todayKey()}"]`).click();

    const tips = page.getByRole('spinbutton', { name: 'Tips', exact: true });

    await tips.scrollIntoViewIfNeeded();
    await tips.fill('-500');
    await tips.blur();
    await expect(page.getByRole('alert').filter({ hasText: 'Tips cannot be negative.' })).toBeInViewport();

    await tips.fill('100000000000000000000');
    await tips.blur();
    await expect(page.getByRole('alert').filter({ hasText: 'An amount must be at most 100 000 000.' })).toBeInViewport();

    // Past the quiet spell after which a draft goes out by itself.
    await page.waitForTimeout(1_200);
    expect(puts).toBe(0);

    // Leaving the day does not take the figure along without a word.
    const [year, month, day] = todayKey().split('-').map(Number);
    const other = new Date(year, month - 1, day === 1 ? 2 : day - 1);
    const otherKey = `${other.getFullYear()}-${String(other.getMonth() + 1).padStart(2, '0')}-${String(other.getDate()).padStart(2, '0')}`;

    await page.locator(`[data-day="${otherKey}"]`).click();
    await expect(page.getByText(/not saved — An amount must be at most 100 000 000\./)).toBeVisible();
    expect(puts).toBe(0);
  });
}
