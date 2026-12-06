import { expect, test } from '@playwright/test';

// The landing speaks Russian whatever the browser says, and so the sign-up
// page it leads to is read here in the language a visitor from it would have.
//
// The site's service worker, once it has taken the page over, sends the page's
// requests itself, where page.route never sees them; whether it has taken over
// by the time a request goes is a race. Without it every request is the page's.
test.use({ locale: 'ru-RU', serviceWorkers: 'block' });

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

test.describe('in Ukrainian', () => {
  test.use({ locale: 'uk-UA' });

  test('a Ukrainian browser is taken to the Ukrainian landing, which says so to the browser', async ({ page }) => {
    await page.goto('/');

    await page.waitForURL(/\/uk\/?$/);
    await expect(page.locator('html')).toHaveAttribute('lang', 'uk');
    await expect(page).toHaveTitle(/зміни, гроші/);
    await expect(page.getByText('Ви працюєте зміну.')).toBeVisible();
    // The trades on the ribbon were Russian whatever the page said.
    await expect(page.locator('main, body').first()).toContainText('Офіціант');
    await expect(page.locator('body')).not.toContainText('Официант');
    await expect(page.locator('meta[property="og:locale"]')).toHaveAttribute('content', 'uk_UA');
    await expect(page.locator('link[rel="alternate"][hreflang="ru"]')).toHaveAttribute('href', 'https://www.shifter.ink');
  });

  test('«Почати безкоштовно» leads to sign-up, which then speaks Ukrainian', async ({ page }) => {
    await page.goto('/uk');

    await page.getByRole('link', { name: 'Почати безкоштовно' }).click();

    await page.waitForURL('**/register**');
    await expect(page.getByRole('heading', { level: 1, name: 'Створити акаунт' })).toBeVisible();
  });

  test('the switch takes a Ukrainian reader to Russian and the choice holds', async ({ page }) => {
    await page.goto('/uk');

    await page.getByRole('link', { name: 'Рус' }).first().click();

    await page.waitForURL(/\/$/);
    await expect(page.locator('html')).toHaveAttribute('lang', 'ru');
    await expect(page.getByText('Вы работаете смену.')).toBeVisible();

    // Chosen by hand, so a reload no longer follows the browser back to /uk.
    await page.reload();
    await expect(page.getByText('Вы работаете смену.')).toBeVisible();
    await expect(page).toHaveURL(/\/$/);
  });
});
