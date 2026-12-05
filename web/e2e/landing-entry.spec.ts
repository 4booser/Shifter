import { expect, test } from '@playwright/test';

// The landing speaks Russian whatever the browser says, and so the sign-up
// page it leads to is read here in the language a visitor from it would have.
test.use({ locale: 'ru-RU' });

for (const width of [390, 1280]) {
  test(`«Начать бесплатно» opens the sign-up form, not the sign-in one (${width} px)`, async ({ page }) => {
    await page.setViewportSize({ width, height: 900 });
    await page.goto('/');

    await page.getByRole('link', { name: 'Начать бесплатно' }).click();

    await page.waitForURL('**/register**');
    await expect(page.getByRole('heading', { level: 1, name: 'Создать аккаунт' })).toBeVisible();
    await expect(page).toHaveTitle(/^Создать аккаунт/);
  });
}

test('every invitation to start leads to sign-up, and «Войти» still to sign-in', async ({ page }) => {
  await page.goto('/');

  for (const name of ['Начать бесплатно', 'Открыть в браузере — бесплатно', 'Создать аккаунт']) {
    for (const link of await page.getByRole('link', { name, exact: true }).all()) {
      await expect(link).toHaveAttribute('href', /\/register\/?$/);
    }
  }

  for (const link of await page.getByRole('link', { name: 'Войти', exact: true }).all()) {
    await expect(link).toHaveAttribute('href', /\/login\/?$/);
  }
});

test('the roadmap offers sign-up to somebody who wants to try it', async ({ page }) => {
  await page.goto('/roadmap');

  await page.getByRole('link', { name: 'Попробовать Shifter' }).click();

  await page.waitForURL('**/register**');
  await expect(page.getByRole('heading', { level: 1, name: 'Создать аккаунт' })).toBeVisible();
});

test('an example that would not open says why on the first press, where it was pressed', async ({ page }) => {
  await page.route('**/shifter/v1/demo', (route) =>
    route.fulfill({
      status: 429,
      headers: { 'Retry-After': '600', 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: 'rate_limited', message: 'Too many requests.' }),
    }),
  );

  await page.goto('/');
  await page.getByRole('button', { name: 'Посмотреть на примере →' }).click();

  const said = page.getByRole('alert').filter({ hasText: 'Попробуйте через 10 мин' });

  await expect(said).toBeVisible();
  await expect(said.getByRole('link', { name: 'Создать аккаунт' })).toHaveAttribute('href', /\/register\/?$/);
  await expect(page).toHaveURL(/\/$/);
});
