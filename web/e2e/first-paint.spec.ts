import { expect, test, type Page } from '@playwright/test';

import { registerUser, signIn } from './helpers';

/*
 * What a visitor sees before the app has run, and that the app then takes
 * over without a quarrel.
 *
 * Every page is drawn into its HTML at build time, in Russian (see Boot's
 * Prepaint and PRERENDER_LANGUAGE); the landings in their own language. The
 * head script covers the Russian page for anybody who reads another, puts it
 * into their language with the words the build wrote beside it where it has
 * them, and starts their dictionary loading beside the page's own scripts.
 */

/** The dictionaries' chunks, as the build named them in the page. */
async function dictionaries(page: Page): Promise<string[]> {
  return page
    .locator('meta[name^="shifter-dictionary-"]')
    .evaluateAll((metas) => metas.map((meta) => `/_next/${meta.getAttribute('content') ?? ''}`));
}

/** Console errors and uncaught ones, the kind a page that fought its own HTML would print. */
function listen(page: Page): string[] {
  const said: string[] = [];

  page.on('pageerror', (error) => said.push(error.message));
  page.on('console', (message) => {
    if (message.type() !== 'error') return;

    const text = message.text();

    // Not the page's own doing: a missing session asks the server and is
    // told no, and the sign-in button asks Google about this address.
    if (/Failed to load resource|GSI_LOGGER/.test(text)) return;

    said.push(text);
  });

  return said;
}

test.describe('without JavaScript', () => {
  test.use({ javaScriptEnabled: false, locale: 'ru-RU' });

  test('the landing is there to read, all of it', async ({ page }) => {
    await page.goto('/');

    await expect(page.getByRole('heading', { level: 1 })).toContainText('Вы работаете смену.');
    await expect(page.locator('html')).toHaveAttribute('lang', 'ru');

    // The blocks that rise into view once a script reveals them are simply shown.
    const blocks = page.locator('.reveal');

    expect(await blocks.count()).toBeGreaterThan(5);

    for (const block of await blocks.all()) {
      expect(await block.evaluate((element) => getComputedStyle(element).opacity)).toBe('1');
    }
  });

  test('the Ukrainian landing says it is Ukrainian', async ({ page }) => {
    await page.goto('/uk');

    await expect(page.getByRole('heading', { level: 1 })).toContainText('Ви працюєте зміну.');
    await expect(page.locator('html')).toHaveAttribute('lang', 'uk');
  });

  test('sign-in is a form, not a white page', async ({ page }) => {
    await page.goto('/login');

    await expect(page.getByRole('heading', { level: 1, name: 'Войти' })).toBeVisible();
    await expect(page.getByLabel('Логин')).toBeVisible();
    await expect(page.getByLabel('Пароль')).toBeVisible();
  });

  test('an invitation and a new password are there before the app', async ({ page }) => {
    await page.goto('/join?code=ABC123');

    await expect(page.getByRole('heading', { level: 1, name: 'Вас зовут в команду' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Вступить в команду' })).toBeVisible();

    await page.goto('/reset?token=abc');

    await expect(page.getByRole('heading', { level: 1, name: 'Новый пароль' })).toBeVisible();
    await expect(page.getByPlaceholder('Новый пароль')).toBeVisible();
  });

  test('a private page shows the frame of the app', async ({ page }) => {
    await page.goto('/dashboard');

    await expect(page.locator('#prepaint header')).toBeVisible();
  });

  test('the status page does not claim a fault before it has asked', async ({ page }) => {
    await page.goto('/status');

    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Спрашиваем сервис');
  });
});

test.describe('before the app has run', () => {
  // The page as the HTML has it and the head script leaves it: the app's
  // own scripts never arrive.
  test.beforeEach(async ({ page }) => {
    await page.route('**/_next/static/chunks/*.js', (route) => route.abort());
  });

  test.describe('in Russian', () => {
    test.use({ locale: 'ru-RU' });

    test('the sign-in form is shown', async ({ page }) => {
      await page.goto('/login');

      await expect(page.getByRole('heading', { level: 1, name: 'Войти' })).toBeVisible();
    });
  });

  for (const [locale, said] of [
    ['uk-UA', { signIn: 'Увійти', login: 'Логін', join: 'Вступити в команду', reset: 'Новий пароль' }],
    ['en-GB', { signIn: 'Sign in', login: 'Login', join: 'Join the crew', reset: 'New password' }],
  ] as const) {
    test.describe(locale, () => {
      test.use({ locale });

      test('the pages a stranger opens first are in their language from the HTML', async ({ page }) => {
        await page.goto('/login');

        await expect(page.locator('#prepaint')).toBeAttached();
        await expect(page.getByRole('heading', { level: 1, name: said.signIn })).toBeVisible();
        await expect(page.getByLabel(said.login)).toBeVisible();
        await expect(page.getByText('Войти')).toHaveCount(0);

        await page.goto('/join?code=ABC123');
        await expect(page.getByRole('button', { name: said.join })).toBeVisible();

        await page.goto('/reset?token=abc');
        await expect(page.getByRole('heading', { level: 1, name: said.reset })).toBeVisible();
      });

      test('a page whose words the build has not got stays covered, the empty frame does not', async ({ page }) => {
        await page.goto('/roadmap');

        await expect(page.locator('#prepaint')).toBeAttached();
        await expect(page.locator('#prepaint h1')).toBeHidden();

        await page.goto('/dashboard');

        await expect(page.locator('#prepaint header')).toBeVisible();
      });
    });
  }
});

test.describe('the first visit', () => {
  for (const [locale, heading, landing, resetHeading] of [
    ['ru-RU', 'Войти', 'Вы работаете смену.', 'Забыли пароль?'],
    ['uk-UA', 'Увійти', 'Ви працюєте зміну.', 'Забули пароль?'],
    ['en-GB', 'Sign in', 'Вы работаете смену.', 'Forgot the password?'],
  ] as const) {
    test.describe(locale, () => {
      test.use({ locale, serviceWorkers: 'block' });

      test('sign-in and the landing take over their HTML without a quarrel', async ({ page }) => {
        const said = listen(page);
        const fetched: string[] = [];

        page.on('request', (request) => fetched.push(new URL(request.url()).pathname));

        await page.goto('/login');
        await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible();
        // The app's own form, wired up: the one in the HTML is inert.
        await expect(page.locator('#prepaint')).toHaveCount(0);
        await expect(page.locator('html')).toHaveAttribute('lang', locale.slice(0, 2));

        const words = await dictionaries(page);

        expect(words).toHaveLength(2);

        const loaded = fetched.filter((path) => words.includes(path));

        // English needs none; anybody else fetches exactly their own, once.
        if (locale === 'en-GB') expect(loaded).toEqual([]);
        else expect(loaded).toEqual([words[locale === 'ru-RU' ? 0 : 1]]);

        await page.goto('/');
        await expect(page.getByRole('heading', { level: 1 })).toContainText(landing);

        // The two pages whose HTML is a guess at the address: the app draws the real one over it.
        await page.goto('/join?code=AB');
        await expect(page).toHaveURL(/\/login\?returnUrl=/);

        await page.goto('/reset');
        await expect(page.getByRole('heading', { level: 1, name: resetHeading })).toBeVisible();
        await expect(page.locator('#prepaint')).toHaveCount(0);

        expect(said).toEqual([]);
      });
    });
  }

  test.describe('in Russian, where the build’s page was on screen', () => {
    test.use({ locale: 'ru-RU', serviceWorkers: 'block' });

    test('the app draws over it without the page entering a second time', async ({ page }) => {
      await page.goto('/login');
      await expect(page.locator('#prepaint')).toHaveCount(0);

      // The card had risen into view from the HTML; the app's copy of it stays put.
      await expect(page.locator('html')).toHaveAttribute('data-drawn', '');
      expect(await page.locator('.page-enter').evaluate((element) => getComputedStyle(element).animationName)).toBe('none');
      expect(await page.locator('.card.rise').evaluate((element) => getComputedStyle(element).animationName)).toBe('none');

      // The next page enters as pages do.
      await page.getByRole('link', { name: 'Создать' }).click();
      await page.waitForURL('**/register');
      await expect(page.locator('html')).not.toHaveAttribute('data-drawn');
      expect(await page.locator('.page-enter').evaluate((element) => getComputedStyle(element).animationName)).toBe('page-in');
    });
  });

  // The server finds a page by its address with a slash after it too; the
  // router takes the slash off, and the landing stays the landing.
  test.describe('at the Ukrainian landing with a slash after it', () => {
    test.use({ locale: 'uk-UA', serviceWorkers: 'block' });

    test('the landing is still the landing', async ({ page }) => {
      const said = listen(page);

      await page.goto('/uk/');
      await expect(page.getByRole('heading', { level: 1 })).toContainText('Ви працюєте зміну.');
      await page.waitForLoadState('networkidle');

      expect(said).toEqual([]);
    });
  });

  test.describe('at the landing', () => {
    test.use({ locale: 'ru-RU', serviceWorkers: 'block' });

    // A page load, not a step within the app: the first screen rises on its
    // own, and the page does not fade in under it as well.
    test('the first screen rises, the page under it does not fade in', async ({ page }) => {
      await page.goto('/');

      expect(await page.locator('.page-enter').evaluate((element) => getComputedStyle(element).animationName)).toBe('none');
      expect(await page.getByRole('heading', { level: 1 }).evaluate((element) => getComputedStyle(element).animationName)).toBe('rise');

      // Any other page still enters as pages do.
      await page.getByRole('link', { name: 'Войти' }).first().click();
      await page.waitForURL('**/login');
      expect(await page.locator('.page-enter').evaluate((element) => getComputedStyle(element).animationName)).toBe('page-in');
    });
  });

  test('somebody signed in who opens the landing is taken to their calendar', async ({ page }) => {
    await signIn(page, await registerUser());

    await page.goto('/');

    await page.waitForURL('**/dashboard');
  });
});

test.describe('the way home', () => {
  test.use({ locale: 'uk-UA' });

  // A step within the app would draw the Russian landing and skip the
  // landing's own script, which sends a Ukrainian reader to theirs.
  for (const from of ['/status', '/roadmap', '/no-such-page']) {
    test(`from ${from} is a whole page load`, async ({ page }) => {
      await page.goto(from);

      await page.getByRole('link', { name: 'Shifter' }).first().click();

      await page.waitForURL(/\/uk$/);
      await expect(page.getByRole('heading', { level: 1 })).toContainText('Ви працюєте зміну.');
    });
  }
});

test('an address with no page is answered with the app’s 404, not the landing', async ({ page }) => {
  const said = listen(page);
  const response = await page.goto('/somewhere/nobody/built');

  expect(response?.status()).toBe(404);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/There is no such page|Такой страницы нет/);
  expect(said).toEqual([]);
});

test.describe('the landing’s pictures', () => {
  test.use({ locale: 'ru-RU', viewport: { width: 390, height: 844 }, deviceScaleFactor: 3 });

  test('wait for the reader to scroll to them, and weigh little when they come', async ({ page }) => {
    const pictures = new Map<string, number>();

    page.on('response', async (response) => {
      const path = new URL(response.url()).pathname;

      if (!path.startsWith('/landing/')) return;

      pictures.set(path, (await response.body()).length);
    });

    await page.goto('/');
    await page.waitForLoadState('networkidle');

    expect([...pictures.keys()]).toEqual([]);

    for (const picture of await page.locator('img[src^="/landing/"]').all()) {
      await expect(picture).toHaveAttribute('loading', 'lazy');
      await expect(picture).toHaveAttribute('decoding', 'async');
      await expect(picture).toHaveAttribute('width', /^\d+$/);
      await expect(picture).toHaveAttribute('height', /^\d+$/);
      await expect(picture).toHaveAttribute('srcset', /\.webp \d+w/);
      await expect(picture).toHaveAttribute('sizes', /.+/);
    }

    for (const picture of await page.locator('img[src^="/landing/"]').all()) {
      await picture.scrollIntoViewIfNeeded();
      await expect.poll(() => picture.evaluate((image: HTMLImageElement) => image.complete && image.naturalWidth > 0)).toBe(true);
    }

    await page.waitForLoadState('networkidle');

    expect(pictures.size).toBe(3);
    expect([...pictures.values()].reduce((sum, bytes) => sum + bytes, 0)).toBeLessThanOrEqual(100 * 1024);
  });
});
