import { create } from 'zustand';

import { api, getSession, onAuthLost, Session, sessionStore, setSession } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import { AUTH_PATHS } from '@/lib/auth-session';
import { DEMO_PATH } from '@/lib/demo';
import { adoptPhone, forgetPerson } from '@/lib/forget-person';
import { phoneToken } from '@/lib/notifications';
import { rosterSavers } from '@/lib/roster-api';
import { useOutbox } from '@/store/outbox';

/**
 * How long signing out waits for the server. Long enough for a slow network,
 * short enough that nobody is left looking at a spinner: signing out ends on
 * the phone whatever the server says.
 */
const SIGN_OUT_WAIT_MS = 5_000;

interface SessionState {
  /** null = signed out; undefined = still reading the keychain. */
  session: Session | null | undefined;
  hydrate: () => Promise<void>;
  signIn: (login: string, password: string) => Promise<'ok' | { ticket: string }>;
  /** The second half of a two-factor sign-in: six digits, or eight from the backup sheet. */
  completeTwoFactor: (ticket: string, code: string) => Promise<void>;
  register: (login: string, password: string, firstName: string, lastName: string | null) => Promise<void>;
  /** A Google id_token in, a session out — the same envelope password login answers with. */
  googleSignIn: (credential: string) => Promise<void>;
  /** An example account, opened without a login: the same envelope, from the demo door. */
  demo: () => Promise<void>;
  /**
   * Ends the session on the server and forgets the person on this phone.
   * `gone`: the account itself was just removed, and there is no session left
   * on the server to end.
   */
  signOut: (how?: { gone?: boolean }) => Promise<void>;
  /** Ends every session of the account, on every device, then this one. Throws, and stays signed in, if the server could not be told. */
  signOutEverywhere: () => Promise<void>;
}

/** Sign-in answers a session, or, where the account has a second factor, a ticket for the code screen. */
const challenged = (answer: Session | Wire.TwoFactorChallengeDto): answer is Wire.TwoFactorChallengeDto =>
  'two_factor_required' in answer && answer.two_factor_required === true && answer.ticket !== undefined;

/** The person is forgotten and the session goes, in that order: the edits dropped are found by the session that says whose they are. */
async function leave(set: (state: Partial<SessionState>) => void): Promise<void> {
  await forgetPerson();
  await setSession(null);
  set({ session: null });
}

export const useSession = create<SessionState>((set) => ({
  session: undefined,

  hydrate: async () => {
    onAuthLost(() => {
      // The server ended it: the bank goes, what its owner comes back for stays.
      void forgetPerson({ ended: true });
      set({ session: null });
    });
    const stored = await sessionStore.load();

    void setSession(stored);

    if (stored !== null) await adoptPhone(stored.access_token);

    set({ session: stored });
  },

  signIn: async (login, password) => {
    const response = await api<Session | Wire.TwoFactorChallengeDto>(AUTH_PATHS.login, {
      body: { login, password },
    });

    // The password held; the ticket is the claim check for the code screen.
    if (challenged(response)) return { ticket: response.ticket };

    void setSession(response);
    await adoptPhone(response.access_token);
    set({ session: response });

    return 'ok';
  },

  completeTwoFactor: async (ticket, code) => {
    const response = await api<Session>(AUTH_PATHS.loginSecondFactor, {
      body: { ticket, code: code.trim() },
    });

    void setSession(response);
    await adoptPhone(response.access_token);
    set({ session: response });
  },

  register: async (login, password, firstName, lastName) => {
    const response = await api<Session>(AUTH_PATHS.register, {
      body: { login, password, first_name: firstName, last_name: lastName },
    });

    void setSession(response);
    await adoptPhone(response.access_token);
    set({ session: response });
  },

  googleSignIn: async (credential) => {
    // Like the web: Google vouches for the person, so no second factor stands in the way here.
    const response = await api<Session>(AUTH_PATHS.google, { body: { credential } });

    void setSession(response);
    await adoptPhone(response.access_token);
    set({ session: response });
  },

  demo: async () => {
    const response = await api<Session>(DEMO_PATH, { method: 'POST' });

    void setSession(response);
    await adoptPhone(response.access_token);
    set({ session: response });
  },

  signOut: async ({ gone = false } = {}) => {
    const session = getSession();

    if (session !== null && !gone) {
      // One call that needs no access token, which may well have run out: the
      // refresh token ends the session, and the phone's push token, named with
      // it, stops this account's reminders reaching a phone it has left.
      await api(AUTH_PATHS.logout, {
        body: { refresh_token: session.refresh_token, device_token: await phoneToken() },
        wait: SIGN_OUT_WAIT_MS,
      }).catch(() => undefined);
    }

    await leave(set);
  },

  signOutEverywhere: async () => {
    // The server forgets every phone and browser of the account, this one too.
    await api(AUTH_PATHS.logoutEverywhere, { method: 'POST', body: {} });
    await leave(set);
  },
}));

// Unsent cells belong to whoever wrote them, and the next to sign in is not them.
useSession.subscribe(({ session }, before) => {
  if (session === null) rosterSavers.forgetAll();

  // Writes held without a network go out under the account that made them,
  // and the calendar shows only those of whoever is signed in.
  if (session?.access_token !== before.session?.access_token) void useOutbox.getState().regroup();
});
