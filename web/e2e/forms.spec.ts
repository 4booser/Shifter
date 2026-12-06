import { expect, test } from '@playwright/test';

import { registerUser, signIn, someAddress } from './helpers';

// The site's service worker, once it has taken the page over, sends the page's
// requests itself, where page.route never sees them; whether it has taken over
// by the time a request goes is a race. Without it every request is the page's.
test.use({ serviceWorkers: 'block' });

const WIDTHS = [390, 1280];

test.describe('the sign-in form', () => {
  test('an empty form names the fields that are missing and goes to the first of them', async ({ page }) => {
    await page.goto('/login');
    await page.getByRole('button', { name: 'Sign in' }).click();

    const login = page.getByLabel('Login', { exact: true });

    await expect(login).toHaveAttribute('aria-invalid', 'true');
    await expect(page.getByLabel('Password', { exact: true })).toHaveAttribute('aria-invalid', 'true');
    await expect(page.getByText('Enter your login.')).toBeVisible();
    await expect(login).toBeFocused();
  });

  test('a wrong password leaves the focus in the form, not on the page', async ({ page }) => {
    const user = await registerUser();

    await page.setExtraHTTPHeaders({ 'X-Forwarded-For': someAddress() });
    await page.goto('/login');
    await page.getByLabel('Login', { exact: true }).fill(user.login);
    await page.getByLabel('Password', { exact: true }).fill('WrongWrong1@');
    await page.getByRole('button', { name: 'Sign in' }).click();

    await expect(page.getByText('Wrong login or password.')).toBeVisible({ timeout: 10_000 });
    expect(await page.evaluate(() => document.activeElement?.tagName)).not.toBe('BODY');
  });
});

test.describe('the sign-up form', () => {
  test('signs up without a surname, as the button promises', async ({ page }) => {
    await page.setExtraHTTPHeaders({ 'X-Forwarded-For': someAddress() });
    await page.goto('/register');

    await page.getByLabel('First name', { exact: true }).fill('Аня');
    await page.getByLabel('Login', { exact: true }).fill(`m4b${Date.now().toString(36)}`);
    await page.getByLabel('Password', { exact: true }).fill('e2e-password-12345');

    const button = page.getByRole('button', { name: 'Create account', exact: true });

    await expect(button).toBeEnabled();
    await expect(button).not.toHaveAttribute('aria-disabled', 'true');
    await button.click();

    await page.waitForURL('**/dashboard**', { timeout: 15_000 });
  });

  test('without a first name it says why instead of greying the button out', async ({ page }) => {
    await page.goto('/register');

    await page.getByLabel('Login', { exact: true }).fill('somebody');
    await page.getByLabel('Password', { exact: true }).fill('e2e-password-12345');
    await page.getByRole('button', { name: 'Create account', exact: true }).click();

    const first = page.getByLabel('First name', { exact: true });

    await expect(first).toHaveAttribute('aria-invalid', 'true');
    await expect(first).toBeFocused();
    await expect(page).toHaveURL(/\/register/);
  });
});

for (const width of WIDTHS) {
  test(`a double click records one payment, not two (${width} px)`, async ({ page }) => {
    const user = await registerUser();

    await page.setViewportSize({ width, height: 900 });
    await signIn(page, user);

    let posts = 0;

    await page.route('**/shifter/v1/payouts', async (route) => {
      if (route.request().method() !== 'POST') return route.fallback();

      posts += 1;
      // Slow enough that the second click lands while the first is still out.
      await new Promise((resolve) => setTimeout(resolve, 600));

      return route.fallback();
    });

    await page.goto('/payouts');
    await page.getByRole('button', { name: 'Record a payment' }).first().click();

    const dialog = page.getByRole('dialog', { name: 'Record a payment' });

    await dialog.getByLabel('Amount received', { exact: true }).fill('1500');
    await dialog.getByRole('button', { name: 'Record payment' }).dblclick();

    await expect(dialog).toBeHidden({ timeout: 10_000 });
    expect(posts).toBe(1);
  });
}

interface AxSource {
  type: string;
  attribute?: string;
  value?: { value?: unknown };
  superseded?: boolean;
}

interface AxNode {
  ignored: boolean;
  role?: { value?: string };
  name?: { value?: string; sources?: AxSource[] };
}

const TYPED_INTO = new Set(['textbox', 'searchbox', 'combobox', 'spinbutton']);

for (const path of ['/team', '/gigs', '/assistant', '/bank', '/account']) {
  test(`no field on ${path} is named by its placeholder`, async ({ page }) => {
    const user = await registerUser();

    await signIn(page, user);
    await page.goto(path);
    await expect(page.locator('h1').first()).toBeVisible({ timeout: 15_000 });
    await page.waitForLoadState('networkidle');

    const cdp = await page.context().newCDPSession(page);
    const { nodes } = (await cdp.send('Accessibility.getFullAXTree')) as { nodes: AxNode[] };

    const fromPlaceholder = nodes
      .filter((node) => !node.ignored && TYPED_INTO.has(node.role?.value ?? ''))
      .filter((node) => {
        // The source the browser used is the first one that has a value and
        // was not overruled by one before it.
        const used = node.name?.sources?.find((source) => source.value?.value && !source.superseded);

        return used !== undefined && (used.type === 'placeholder' || used.attribute === 'placeholder');
      })
      .map((node) => node.name?.value);

    expect(fromPlaceholder).toEqual([]);
  });
}

test.describe('a login somebody already has', () => {
  test.use({ locale: 'ru-RU' });

  test('is said under the login field, in the reader’s language, not as the server’s English', async ({ page }) => {
    const user = await registerUser();

    await page.setExtraHTTPHeaders({ 'X-Forwarded-For': someAddress() });
    await page.goto('/register');
    await page.getByLabel('Имя', { exact: true }).fill('Аня');
    await page.getByLabel('Логин', { exact: true }).fill(user.login);
    await page.getByLabel('Пароль', { exact: true }).fill('e2e-password-12345');
    await page.getByRole('button', { name: 'Создать аккаунт' }).click();

    const login = page.getByLabel('Логин', { exact: true });

    await expect(page.getByText('Этот логин уже занят. Выберите другой или войдите.')).toBeVisible({ timeout: 10_000 });
    await expect(login).toHaveAttribute('aria-invalid', 'true');
    await expect(login).toBeFocused();
    await expect(page.getByText('User with this login already exists.')).toHaveCount(0);

    // Changed, the complaint goes: it was about that login, not this one.
    await login.fill(`${user.login}x`);
    await expect(login).not.toHaveAttribute('aria-invalid', 'true');
  });
});
