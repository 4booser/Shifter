import { Page, expect } from '@playwright/test';

const BASE = process.env['E2E_BASE'] ?? 'http://localhost:5208';
const API = `${BASE}/shifter/v1`;

export interface E2eUser {
  login: string;
  password: string;
  session: unknown;
  token: string;
}

/** An address nobody else in the run has, in a range that is nobody's on the internet either. */
export const someAddress = (): string => {
  const part = (): number => Math.floor(Math.random() * 254) + 1;

  return `10.${part()}.${part()}.${part()}`;
};

/** A brand-new account per run, so the specs never trip over old state. */
export async function registerUser(): Promise<E2eUser> {
  const login = `e2-${Date.now().toString(36)}${Math.floor(Math.random() * 1296).toString(36)}`;
  const password = 'e2e-password-12345';

  const response = await fetch(`${API}/auth/user/register`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      // Sign-ups are counted per address, and a run makes more of them in a
      // minute than one address is allowed. Each account arrives from its
      // own, which is what separate people look like to the server; nothing
      // stands in front of the server here to write the header instead.
      'X-Forwarded-For': someAddress(),
    },
    body: JSON.stringify({ login, password, first_name: 'E2E', last_name: 'Probe' }),
  });

  if (!response.ok) throw new Error(`register failed: ${response.status}`);

  const session = (await response.json()) as { access_token: string };

  return { login, password, session, token: session.access_token };
}

export async function apiPost(token: string, path: string, body: unknown): Promise<unknown> {
  const response = await fetch(`${API}${path}`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${token}` },
    body: JSON.stringify(body),
  });

  if (!response.ok) throw new Error(`${path} failed: ${response.status} ${await response.text()}`);

  return response.json();
}

export async function apiPut(token: string, path: string, body: unknown): Promise<unknown> {
  const response = await fetch(`${API}${path}`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json', Authorization: `Bearer ${token}` },
    body: JSON.stringify(body),
  });

  if (!response.ok) throw new Error(`${path} failed: ${response.status} ${await response.text()}`);

  // Some writes answer with no content at all: the roster's cells, for one.
  return response.status === 204 ? null : response.json();
}

export async function apiGet(token: string, path: string): Promise<unknown> {
  const response = await fetch(`${API}${path}`, {
    headers: { Authorization: `Bearer ${token}` },
  });

  if (!response.ok) throw new Error(`${path} failed: ${response.status}`);

  return response.json();
}

/**
 * Creates the one template every scenario leans on.
 *
 * `autoClock: false` where a scenario counts today's money: a template that
 * clocks itself counts today as worked only once 19:00 has passed, and the
 * figure would depend on the hour the run happened to start.
 */
export async function createShiftTemplate(token: string, { autoClock }: { autoClock?: boolean } = {}): Promise<number> {
  const shift = (await apiPost(token, '/shifts', {
    name: 'Bar',
    symbol: '🍸',
    location_id: null,
    colour: null,
    start_time: '11:00',
    end_time: '19:00',
    salary_period: 'hour',
    salary_amount: 100,
    break_minutes: 0,
    ...(autoClock === undefined ? {} : { auto_clock: autoClock }),
  })) as { id: number };

  return shift.id;
}

/** Signs the page in by planting the stored session before any script runs. */
export async function signIn(page: Page, user: E2eUser): Promise<void> {
  await page.addInitScript((session) => {
    localStorage.setItem('shifter.session', JSON.stringify(session));
    // The tour would shade the very elements the specs click.
    localStorage.setItem('shifter.tour.v1', 'seen');
  }, user.session);
}

export async function openDashboard(page: Page): Promise<void> {
  await page.goto('/dashboard');
  await expect(page.locator('[data-day]').first()).toBeVisible({ timeout: 15_000 });
}

export function todayKey(): string {
  const now = new Date();

  return `${now.getFullYear()}-${`${now.getMonth() + 1}`.padStart(2, '0')}-${`${now.getDate()}`.padStart(2, '0')}`;
}
