import { expect, test } from '@playwright/test';

import { registerUser, signIn } from './helpers';

// A reply to somebody's listing is sent to /my-listings, the phone's screen.
// On the web the service worker opens /gigs?view=mine instead, and the page
// has to open on that tab rather than on the board.
test('the gigs page opens on the person’s own listings when asked to', async ({ page }) => {
  await signIn(page, await registerUser());

  await page.goto('/gigs?view=mine');

  await expect(page.getByRole('button', { name: /^My listings/ })).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByRole('button', { name: 'Board' })).toHaveAttribute('aria-pressed', 'false');
});
