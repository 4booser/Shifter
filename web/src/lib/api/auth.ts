'use client';

import type * as Wire from '@/lib/api/schema';
import { dropDataCache, forgetPerson } from '@/lib/auth/device';
import { AUTH_BASE, AUTH_COLOURS, AUTH_PATHS } from '@/lib/auth/session';
import { disablePush } from '@/lib/push';

import { api, AuthResponse, clearSession, readSession, saveSession } from './http';

const AUTH = AUTH_BASE;

/** A sign-in begins with nothing answered for anybody before it. */
async function begin(response: AuthResponse): Promise<void> {
  await dropDataCache();
  saveSession(response);
}

export type CurrentUser = Wire.MeDto;

/** What the rule says should have been put aside by now: a percent of zero means the rule is off; saved is the share of the tips since it started; reaches is when the goal is met at this pace, where that can be said at all. */
export type TipJarState = Wire.TipJarStateDto;

/**
 * ProfileDto. rest_hours is the rest between shifts this person counts as
 * enough, in hours; two_factor whether a second factor is on; monthly_letter
 * whether they asked for the month's letter, off unless they did; is_demo a
 * throwaway account somebody pressed «look around» to get.
 */
export type Profile = Wire.ProfileDto;

/** The invite code, minted on first ask, and how many people came through it. Null where none could be minted. */
export type Referral = Wire.ReferralDto;

/** RegisterDto. The referral is whoever's invite link brought them here; the server ignores unknown ones. */
export type RegisterRequest = Omit<Wire.RegisterDto, 'referral'> & Partial<Pick<Wire.RegisterDto, 'referral'>>;

/** Constraints enforced by SignInService.RegisterAsync, mirrored so the form can reject bad input before a round trip; the… */
export const LOGIN_MIN_LENGTH = 4;
export const LOGIN_MAX_LENGTH = 20;
export const ALLOWED_CHARS = /^[a-zA-Z0-9@._-]+$/;
// What a password may be is not here: that rule is shared with the phone and
// lives in @/lib/auth/password-rules.

export const authApi = {
  async register(request: RegisterRequest): Promise<void> {
    await begin(await api<AuthResponse>(AUTH_PATHS.register, { body: request }));
  },

  async login(request: Wire.LoginDto): Promise<string | null> {
    const response = await api<AuthResponse | Wire.TwoFactorChallengeDto>(AUTH_PATHS.login, { body: request });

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

  googleConfig: () => api<Wire.GoogleConfigDto>(`${AUTH}/google/config`),

  me: () => api<CurrentUser>(`${AUTH}/me`),

  /** Revokes the refresh token server-side, then clears the session. */
  /** The second half of a two-factor sign-in. */
  async loginSecondFactor(ticket: string, code: string): Promise<void> {
    await begin(await api<AuthResponse>(AUTH_PATHS.loginSecondFactor, { body: { ticket, code } }));
  },

  twoFactorSetup: () => api<Wire.TwoFactorSetupDto>(`${AUTH}/2fa/setup`, { method: 'POST', body: {} }),
  twoFactorEnable: (code: string) => api<Wire.BackupCodesDto>(`${AUTH}/2fa/enable`, { body: { code } }),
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
    await api<Wire.LogoutResultDto>(AUTH_PATHS.logoutEverywhere, { method: 'POST', body: {} });
    await letGo?.();
    await forgetPerson();
    clearSession();
  },
};

export const passwordApi = {
  /** Always resolves: the server refuses to say whether the address is known. */
  forgot: (email: string) =>
    api<Wire.ForgotAnswerDto | Wire.DevResetTokenDto>('/shifter/v1/auth/password/forgot', { body: { email } }),
  reset: (token: string, password: string) =>
    api<void>('/shifter/v1/auth/password/reset', { body: { token, password } }),
};

/** What the public card shows. `slug` is read-only: the server mints it. */
export type CardSettings = Wire.CardSettingsDto;

export const accountApi = {
  /** The palette this person saved to reuse, kept on the account. */
  setColours: (colours: string[]) =>
    api<Wire.PresetsDto>(AUTH_COLOURS, { method: 'PUT', body: { colours } }),
  card: () => api<CardSettings>('/shifter/v1/account/card'),
  setCard: (body: Omit<CardSettings, 'slug'>) =>
    api<CardSettings>('/shifter/v1/account/card', { method: 'PUT', body }),
  referral: () => api<Referral>('/shifter/v1/account/referral'),
  setLetter: (on: boolean) =>
    api<Wire.LetterDto>('/shifter/v1/account/avatar/letter', { method: 'PUT', body: { on } }),
  setEmail: (email: string | null) =>
    api<Wire.EmailDto>('/shifter/v1/account/avatar/email', { method: 'PUT', body: { email } }),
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
    api<Wire.TipJarDto>('/shifter/v1/auth/tip-jar', {
      method: 'PUT',
      body: { percent, goal },
    }),
  /** The rest between shifts to be told about. Eleven is the EU daily rule. */
  setRest: (rest_hours: number) =>
    api<Wire.RestDto>('/shifter/v1/auth/rest', { method: 'PUT', body: { rest_hours } }),
  remove: (password: string | null, confirm_login: string) =>
    api<void>('/shifter/v1/account', { method: 'DELETE', body: { password, confirm_login } }),
};
