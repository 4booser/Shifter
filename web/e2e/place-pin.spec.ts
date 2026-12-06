import { Page, expect, test } from '@playwright/test';

import { E2eUser, openDashboard, registerUser, signIn } from './helpers';

/**
 * «I am here now» on a place of work: the only way the web pins a place.
 *
 * On production the proxy's Permissions-Policy switched geolocation off for
 * the site itself, so in Chromium the button only stopped spinning and the
 * pin was never set. The header is checked after every release by
 * scripts/headers-check.sh and before it in EdgeHeadersTests; nothing stands
 * in front of the server here, so this is the button itself: with a position
 * it fills one in, and without one it says why.
 */

let user: E2eUser;

test.beforeAll(async () => {
  user = await registerUser();
});

async function openPlaceForm(page: Page): Promise<void> {
  await signIn(page, user);
  await openDashboard(page);
  await page.getByRole('button', { name: 'Add a place' }).first().click();
  await expect(page.getByRole('dialog')).toBeVisible();
}

test.describe('a place pinned where the person stands', () => {
  test.use({ permissions: ['geolocation'], geolocation: { latitude: 50.4501, longitude: 30.5234 } });

  test('takes the position the browser gives', async ({ page }) => {
    await openPlaceForm(page);

    await page.getByRole('button', { name: /I am here now/ }).click();

    await expect(page.getByText('50.4501, 30.5234')).toBeVisible();
    await expect(page.getByRole('button', { name: /I am here — update/ })).toBeVisible();
    await expect(page.getByRole('alert').filter({ hasText: /location/ })).toHaveCount(0);
  });
});

test.describe('a place pinned without a position', () => {
  test('says the browser did not share one, rather than only stopping', async ({ page }) => {
    // Asked and refused, as when the person says no or a policy forbids it.
    await page.addInitScript(() => {
      navigator.geolocation.getCurrentPosition = (_found, failed) =>
        failed?.({ code: 1, message: 'User denied Geolocation', PERMISSION_DENIED: 1, POSITION_UNAVAILABLE: 2, TIMEOUT: 3 } as GeolocationPositionError);
    });

    await openPlaceForm(page);

    await page.getByRole('button', { name: /I am here now/ }).click();

    await expect(page.getByRole('alert').filter({ hasText: 'The browser did not share your location.' })).toBeVisible();
    await expect(page.getByRole('button', { name: /I am here now/ })).toBeEnabled();
  });

  test('says it took too long when the position never came', async ({ page }) => {
    await page.addInitScript(() => {
      navigator.geolocation.getCurrentPosition = (_found, failed) =>
        failed?.({ code: 3, message: 'Timeout expired', PERMISSION_DENIED: 1, POSITION_UNAVAILABLE: 2, TIMEOUT: 3 } as GeolocationPositionError);
    });

    await openPlaceForm(page);

    await page.getByRole('button', { name: /I am here now/ }).click();

    await expect(page.getByRole('alert').filter({ hasText: 'Finding your location took too long.' })).toBeVisible();
  });
});
