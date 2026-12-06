'use client';

import { dropDataCache, forgetPerson } from '@/lib/auth/device';
import { AUTH_BASE, AUTH_PATHS } from '@/lib/auth/session';
import { disablePush } from '@/lib/push';

import { api, AuthResponse, clearSession, readSession, saveSession } from './http';

const AUTH = AUTH_BASE;

/** A sign-in begins with nothing answered for anybody before it. */
async function begin(response: AuthResponse): Promise<void> {
  await dropDataCache();
  saveSession(response);
}

export interface CurrentUser {
  id: number;
  login: string;
}

/** What the rule says should have been put aside by now. */
export interface TipJarState {
  /** The share, as a percent. Zero means the rule is off. */
  percent: number;
  goal: number;
  /** Tips earned since the rule started. */
  tips_since: number;
  /** The share of them: what should be in the jar. */
  saved: number;
  days: number;
  from: string | null;
  /** When the goal is reached at this pace, where that can be said at all. */
  reaches: string | null;
}

/** Mirrors ProfileDto. */
export interface Profile {
  email: string | null;
  avatar_kind: string | null;
  avatar_data: string | null;
  contact_phone: string | null;
  contact_telegram: string | null;
  id: number;
  login: string;
  first_name: string;
  last_name: string | null;
  has_password: boolean;
  google_linked: boolean;
  created_at: string;
  monthly_goal: number | null;
  /** Rest between shifts this person counts as enough, in hours. */
  rest_hours: number;
  colour_presets?: string[] | null;
  /** Whether a second factor is on. */
  two_factor: boolean;
  /** Whether they asked for the month's letter. Off unless they did. */
  monthly_letter: boolean;
  /** A throwaway account somebody pressed «look around» to get. */
  is_demo: boolean;
}

/** Constraints enforced by RegisterHandler, mirrored so the form can reject bad input before a round trip; the… */
export const LOGIN_MIN_LENGTH = 4;
export const LOGIN_MAX_LENGTH = 20;
export const ALLOWED_CHARS = /^[a-zA-Z0-9@._-]+$/;
// What a password may be is not here: that rule is shared with the phone and
// lives in @/lib/auth/password-rules.

export const authApi = {
  async register(request: {
    login: string;
    password: string;
    first_name: string;
    last_name: string | null;
    /** Whoever's invite link brought them here; the server ignores unknown ones. */
    referral?: string | null;
  }): Promise<void> {
    await begin(await api<AuthResponse>(AUTH_PATHS.register, { body: request }));
  },

  async login(request: { login: string; password: string }): Promise<string | null> {
    const response = await api<AuthResponse | { two_factor_required: true; ticket: string }>(
      AUTH_PATHS.login,
      { body: request },
    );

    // The password held but a code stands in the way: hand the ticket back
    // instead of a session, and the form asks its second question.
    if ('two_factor_required' in response) return response.ticket;

    await begin(response);

    return null;
  },

  async googleSignIn(
    credential: string,
    names?: { first_name: string; last_name: string | null },
  ): Promise<void> {
    await begin(
      await api<AuthResponse>(AUTH_PATHS.google, {
        body: {
          credential,
          first_name: names?.first_name ?? null,
          last_name: names?.last_name ?? null,
        },
      }),
    );
  },

  /** The whole application, on invented work. */
  async demo(): Promise<void> {
    await begin(await api<AuthResponse>('/shifter/v1/demo', { method: 'POST' }));
  },

  googleConfig: () => api<{ client_id: string | null }>(`${AUTH}/google/config`),

  me: () => api<CurrentUser>(`${AUTH}/me`),

  /** Revokes the refresh token server-side, then clears the session. */
  /** The second half of a two-factor sign-in. */
  async loginSecondFactor(ticket: string, code: string): Promise<void> {
    await begin(await api<AuthResponse>(AUTH_PATHS.loginSecondFactor, { body: { ticket, code } }));
  },

  twoFactorSetup: () => api<{ secret: string; otpauth_url: string }>(`${AUTH}/2fa/setup`, { method: 'POST', body: {} }),
  twoFactorEnable: (code: string) => api<{ backup_codes: string[] }>(`${AUTH}/2fa/enable`, { body: { code } }),
  twoFactorDisable: (code: string) => api<void>(`${AUTH}/2fa/disable`, { body: { code } }),

  /**
   * Ends this session on the server and forgets the person on this device:
   * the bank token, the offline copy of their answers, their reminders. The
   * caller then loads the sign-in page afresh, which leaves nothing of them in
   * memory either. Days saved without a network stay, marked as theirs, for
   * when they are back, unless `letGo` takes them: it runs while the session
   * still says whose they are.
   */
  async logout(letGo?: () => Promise<void>): Promise<void> {
    const session = readSession();

    // While the session still speaks for them, so the server lets go of this
    // browser's subscription and the next person is not reminded of their shifts.
    await disablePush().catch(() => undefined);

    if (session !== null) {
      void api(AUTH_PATHS.logout, { body: { refresh_token: session.refresh_token }, keepalive: true }).catch(
        () => undefined,
      );
    }

    await letGo?.();
    await forgetPerson();
    clearSession();
  },

  /** The same for every device of the account. Where the server cannot be told, nothing here is touched, `letGo` included. */
  async logoutEverywhere(letGo?: () => Promise<void>): Promise<void> {
    await disablePush().catch(() => undefined);
    await api<{ revoked: number }>(AUTH_PATHS.logoutEverywhere, { method: 'POST', body: {} });
    await letGo?.();
    await forgetPerson();
    clearSession();
  },
};

export const passwordApi = {
  /** Always resolves: the server refuses to say whether the address is known. */
  forgot: (email: string) =>
    api<{ dev_token?: string }>('/shifter/v1/auth/password/forgot', { body: { email } }),
  reset: (token: string, password: string) =>
    api<void>('/shifter/v1/auth/password/reset', { body: { token, password } }),
};

/** What the public card shows. `slug` is read-only: the server mints it. */
export interface CardSettings {
  on: boolean;
  show_places: boolean;
  show_money: boolean;
  slug: string | null;
}

export const accountApi = {
  /** The palette this person saved to reuse, kept on the account. */
  setColours: (colours: string[]) =>
    api<{ colours: string[] }>('/shifter/v1/auth/colours', { method: 'PUT', body: { colours } }),
  card: () => api<CardSettings>('/shifter/v1/account/card'),
  setCard: (body: { on: boolean; show_places: boolean; show_money: boolean }) =>
    api<CardSettings>('/shifter/v1/account/card', { method: 'PUT', body }),
  referral: () => api<{ code: string; invited: number }>('/shifter/v1/account/referral'),
  setLetter: (on: boolean) =>
    api<{ on: boolean }>('/shifter/v1/account/avatar/letter', { method: 'PUT', body: { on } }),
  setEmail: (email: string | null) =>
    api<{ email: string | null }>('/shifter/v1/account/avatar/email', { method: 'PUT', body: { email } }),
  // Kept for a minute: the frame asks for it on every page, the colour
  // palette asks as well, and it changes only when this person changes it.
  get: () => api<Profile>('/shifter/v1/account', { keep: 60_000 }),
  update: (first_name: string, last_name: string | null) =>
    api<Profile>('/shifter/v1/account', { method: 'PUT', body: { first_name, last_name } }),
  changePassword: (current_password: string | null, new_password: string) =>
    api<Profile>('/shifter/v1/account/password', {
      method: 'PUT',
      body: { current_password, new_password },
    }),
  linkGoogle: (credential: string) =>
    api<Profile>('/shifter/v1/account/google', { body: { credential } }),
  unlinkGoogle: () => api<Profile>('/shifter/v1/account/google', { method: 'DELETE' }),
  /** A share of tips put aside on paper. */
  tipJar: () => api<TipJarState>('/shifter/v1/auth/tip-jar'),
  setTipJar: (percent: number, goal: number) =>
    api<{ percent: number; goal: number }>('/shifter/v1/auth/tip-jar', {
      method: 'PUT',
      body: { percent, goal },
    }),
  /** The rest between shifts to be told about. Eleven is the EU daily rule. */
  setRest: (rest_hours: number) =>
    api<{ rest_hours: number }>('/shifter/v1/auth/rest', { method: 'PUT', body: { rest_hours } }),
  remove: (password: string | null, confirm_login: string) =>
    api<void>('/shifter/v1/account', { method: 'DELETE', body: { password, confirm_login } }),
};
