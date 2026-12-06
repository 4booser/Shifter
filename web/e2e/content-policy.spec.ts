import { createHash } from 'node:crypto';
import { readdirSync } from 'node:fs';
import path from 'node:path';

import { Page, expect, test } from '@playwright/test';

import { apiPost, apiPut, registerUser, signIn } from './helpers';

/*
 * The content policy, checked where it applies: in a browser, against the
 * site as built and served.
 *
 * The app's policy goes out Report-Only until it is switched on, and a
 * report-only refusal is still written to the console as one. So a walk with
 * nothing about the policy in the console is a walk that would have passed
 * enforced — which is the evidence the switch waits on.
 */

const OUT = path.join(__dirname, '..', 'out');

/** The policy a response went out with, whichever of the two headers carries it. */
const policyOf = (headers: Record<string, string>): string =>
  headers['content-security-policy-report-only'] ?? headers['content-security-policy'] ?? '';

const directive = (policy: string, name: string): string =>
  policy
    .split(';')
    .map((part) => part.trim())
    .find((part) => part.startsWith(`${name} `)) ?? '';

/** Everything the browser said about the policy, and every report it sent. */
function watch(page: Page): string[] {
  const said: string[] = [];

  page.on('console', (message) => {
    if (/content security policy|content-security-policy/i.test(message.text())) said.push(message.text());
  });
  page.on('request', (request) => {
    if (request.url().includes('/shifter/v1/status/csp')) said.push(`report: ${request.postData() ?? ''}`);
  });

  return said;
}

/**
 * Google's sign-in, played locally: the same script address, stylesheet,
 * button frame and status call the real library uses, so the policy is
 * tested against Google's addresses without the run depending on Google.
 */
async function fakeGoogle(page: Page): Promise<void> {
  await page.route('https://accounts.google.com/gsi/**', async (route) => {
    const url = new URL(route.request().url());

    if (url.pathname === '/gsi/client') {
      await route.fulfill({
        contentType: 'text/javascript',
        body: `window.google = { accounts: { id: {
          initialize() {},
          renderButton(parent) {
            const style = document.createElement('link');
            style.rel = 'stylesheet';
            style.href = 'https://accounts.google.com/gsi/style';
            document.head.appendChild(style);
            const frame = document.createElement('iframe');
            frame.src = 'https://accounts.google.com/gsi/button?theme=outline';
            frame.title = 'google-button';
            parent.appendChild(frame);
            fetch('https://accounts.google.com/gsi/status?client_id=x', { credentials: 'include' }).catch(() => {});
          },
        } } };`,
      });
    } else if (url.pathname === '/gsi/style') {
      await route.fulfill({ contentType: 'text/css', body: 'iframe{border:0}' });
    } else if (url.pathname === '/gsi/status') {
      await route.fulfill({
        contentType: 'application/json',
        headers: {
          'Access-Control-Allow-Origin': new URL(page.url()).origin,
          'Access-Control-Allow-Credentials': 'true',
        },
        body: '{}',
      });
    } else {
      await route.fulfill({ contentType: 'text/html', body: '<!doctype html><button>Google</button>' });
    }
  });
}

test('every page of the app allows exactly the inline scripts it was built with', async ({ request }) => {
  const pages = readdirSync(OUT).filter((file) => file.endsWith('.html'));

  expect(pages.length).toBeGreaterThan(20);

  for (const file of pages) {
    const name = file.replace(/\.html$/, '');
    const response = await request.get(name === 'index' ? '/' : `/${name}`);

    // The page for an address with no page says so in its status too.
    expect(response.status(), file).toBe(name === '404' ? 404 : 200);

    const script = directive(policyOf(response.headers()), 'script-src');
    const html = await response.text();
    const inline = [...html.matchAll(/<script\b([^>]*)>([\s\S]*?)<\/script\s*>/gi)]
      .filter((match) => !/(^|\s)src\s*=/i.test(match[1] ?? '') && (match[2] ?? '') !== '')
      .map((match) => `'sha256-${createHash('sha256').update(match[2] ?? '').digest('base64')}'`);

    expect(inline.length, `${file} has inline scripts`).toBeGreaterThan(0);

    for (const hash of inline) expect(script, `${file} allows ${hash}`).toContain(hash);

    expect(script, file).toMatch(/^script-src 'self' /);
    expect(script, file).toContain('https://accounts.google.com/gsi/client');
    expect(script, file).not.toContain('unsafe');
  }
});

test('the landing, its themes and the sign-in page with Google on it break no rule', async ({ page }) => {
  const said = watch(page);

  await fakeGoogle(page);

  await page.goto('/');
  await expect(page.getByRole('link', { name: /войти|увійти|sign in/i }).first()).toBeVisible();

  // The landing's own theme dots, each one tried on.
  for (const dot of await page.locator('header button[aria-label]').all()) await dot.click();

  await page.goto('/login');
  await expect(page.frameLocator('iframe[title="google-button"]').getByRole('button')).toBeVisible();

  expect(said).toEqual([]);
});

test('the app signed in, with a theme switched and a photo on the board, breaks no rule', async ({ page }) => {
  const user = await registerUser();
  const said = watch(page);
  const pixel = 'data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=';
  const date = new Date(Date.now() + 3 * 86_400_000).toISOString().slice(0, 10);

  await apiPost(user.token, '/gigs', {
    venue: 'Бар',
    category: 'bartender',
    employment: 'freelance',
    title: 'Бармен',
    city: 'Київ',
    date,
    start: '18:00',
    end: '23:00',
    pay_amount: 900,
    pay_period: 'shift',
    slots: 1,
    photos: [pixel, pixel, pixel],
  });

  await signIn(page, user);

  // The stamp before paint, with everything it can set.
  await page.addInitScript(() => {
    localStorage.setItem(
      'shifter.settings',
      JSON.stringify({ theme: 'night', accent: '#e11d48', fontScale: 17, roundness: 10 }),
    );
  });

  await page.goto('/dashboard');
  await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'night');

  // The theme switched the way a person does it, from the settings.
  await page.evaluate(() => dispatchEvent(new CustomEvent('shifter:cmd', { detail: 'settings' })));

  const themes = page.locator('section', { has: page.locator('.field-label', { hasText: /^(Тема|Theme)$/ }) });

  await themes.getByRole('button').nth(1).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
  await page.keyboard.press('Escape');

  for (const screen of ['/gigs', '/account', '/stats', '/payouts', '/team', '/roster', '/bank', '/report']) {
    await page.goto(screen);
    await page.waitForLoadState('networkidle');
  }

  // The service worker is a script of its own, and registering it is
  // governed by the page's policy.
  const worker = await page.evaluate(async () => (await navigator.serviceWorker.ready).active?.scriptURL ?? '');

  expect(worker).toContain('/sw.js');

  expect(said).toEqual([]);
});

test('the pages written for strangers run nothing and break no rule', async ({ page, request }) => {
  const user = await registerUser();
  const said = watch(page);

  const roster = (await apiPost(user.token, '/rosters', { title: 'Бар' })) as { id: number };
  const person = (await apiPost(user.token, `/rosters/${roster.id}/people`, {
    name: 'Толик',
    position: 'Бар',
    colour: '#1f3a5f',
  })) as { id: number };
  const today = new Date().toISOString().slice(0, 10);

  // A filled cell, so the page draws its colour into a style attribute.
  const cells = await request.put(`/shifter/v1/rosters/${roster.id}/cells`, {
    headers: { Authorization: `Bearer ${user.token}` },
    data: { set: [{ person_id: person.id, date: today, start_time: '11:00', end_time: '22:00' }], clear: [] },
  });

  expect(cells.ok()).toBe(true);

  const shared = (await apiPost(user.token, `/rosters/${roster.id}/share`, null)) as { share_slug: string };
  const pixel = 'data:image/jpeg;base64,/9j/wAARCAFAAUADASIAAhEBAxEB/9k=';
  const gig = (await apiPost(user.token, '/gigs', {
    venue: 'Бар',
    category: 'bartender',
    employment: 'freelance',
    title: 'Бармен',
    city: 'Київ',
    date: new Date(Date.now() + 3 * 86_400_000).toISOString().slice(0, 10),
    start: '18:00',
    end: '23:00',
    pay_amount: 900,
    pay_period: 'shift',
    slots: 1,
    photos: [pixel, pixel, pixel],
  })) as { share_slug: string };
  const card = (await apiPut(user.token, '/account/card', {
    on: true,
    show_places: true,
    show_money: false,
  })) as { slug: string };

  for (const address of [`/r/${shared.share_slug}`, `/g/${gig.share_slug}`, `/c/${card.slug}`, '/letters/stop']) {
    const response = await request.get(address);
    const policy = response.headers()['content-security-policy'] ?? '';

    expect(policy, address).toMatch(/^default-src 'none';/);
    expect(policy, address).not.toContain('script-src');

    await page.goto(address);
    await page.waitForLoadState('load');
  }

  expect(said).toEqual([]);
});
