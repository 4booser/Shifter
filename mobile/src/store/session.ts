import { create } from 'zustand';

import { api, onAuthLost, Session, sessionStore, setSession } from '@/lib/api';
import { AUTH_PATHS } from '@/lib/auth-session';
import { rosterSavers } from '@/lib/roster-api';
import { useOutbox } from '@/store/outbox';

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
  signOut: () => void;
}

export const useSession = create<SessionState>((set) => ({
  session: undefined,

  hydrate: async () => {
    onAuthLost(() => set({ session: null }));
    const stored = await sessionStore.load();

    void setSession(stored);
    set({ session: stored });
  },

  signIn: async (login, password) => {
    const response = await api<Session & { two_factor_required?: boolean; ticket?: string }>(
      AUTH_PATHS.login,
      { body: { login, password } },
    );

    // The password held; the ticket is the claim check for the code screen.
    if (response.two_factor_required === true && response.ticket !== undefined)
      return { ticket: response.ticket };

    void setSession(response);
    set({ session: response });

    return 'ok';
  },

  completeTwoFactor: async (ticket, code) => {
    const response = await api<Session>(AUTH_PATHS.loginSecondFactor, {
      body: { ticket, code: code.trim() },
    });

    void setSession(response);
    set({ session: response });
  },

  register: async (login, password, firstName, lastName) => {
    const response = await api<Session>(AUTH_PATHS.register, {
      body: { login, password, first_name: firstName, last_name: lastName },
    });

    void setSession(response);
    set({ session: response });
  },

  googleSignIn: async (credential) => {
    // Like the web: Google vouches for the person, so no second factor stands in the way here.
    const response = await api<Session>(AUTH_PATHS.google, { body: { credential } });

    void setSession(response);
    set({ session: response });
  },

  signOut: () => {
    void setSession(null);
    set({ session: null });
  },
}));

// Unsent cells belong to whoever wrote them, and the next to sign in is not them.
useSession.subscribe(({ session }, before) => {
  if (session === null) rosterSavers.forgetAll();

  // Writes held without a network go out under the account that made them,
  // and the calendar shows only those of whoever is signed in.
  if (session?.access_token !== before.session?.access_token) void useOutbox.getState().regroup();
});
