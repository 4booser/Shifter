'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { FormEvent, useRef, useState } from 'react';
import { flushSync } from 'react-dom';

import { authApi } from '@/lib/api/auth';
import { apiErrorMessage } from '@/lib/api/http';
import { safeReturnUrl } from '@/lib/auth/return-url';
import { useI18n } from '@/lib/i18n';
import { useTitle } from '@/lib/use-title';
import { AuthCard } from '@/components/auth/auth-card';
import { GoogleButton } from '@/components/auth/google-button';
import { Alert } from '@/components/ui/bits';
import { Field, focusFirstInvalid } from '@/components/ui/field';

function LoginForm() {
  const router = useRouter();
  const { t } = useI18n();
  useTitle('Sign in');

  const [login, setLogin] = useState('');
  const [password, setPassword] = useState('');
  const [peeking, setPeeking] = useState(false);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  /** Set by the first press of «Sign in», after which an empty field says so under itself. */
  const [attempted, setAttempted] = useState(false);
  const form = useRef<HTMLFormElement>(null);

  const loginError = attempted && login === '' ? t('Enter your login.') : null;
  const passwordError = attempted && password === '' ? t('Enter your password.') : null;

  /** The page the person came to sign in from, when it is one of this site's own. Read when it is followed: the origin is the browser's to say, and there is no browser while the page is built. */
  const landing = () =>
    safeReturnUrl(new URLSearchParams(window.location.search).get('returnUrl'), window.location.origin);

  const [ticket, setTicket] = useState<string | null>(null);
  const [code, setCode] = useState('');
  /** Set by a press of «Confirm» with too few digits, after which the code field says what it wants. */
  const [codeAttempted, setCodeAttempted] = useState(false);
  const codeError = codeAttempted && code.length < 6 ? t('Enter all six digits, or the eight of a backup code.') : null;

  /* Looking costs nothing. */
  const [showing, setShowing] = useState(false);

  const show = async () => {
    if (showing || pending) return;

    setShowing(true);
    setError(null);

    try {
      await authApi.demo();
      router.replace('/dashboard');
    } catch (fault) {
      setError(apiErrorMessage(fault));
      setShowing(false);
    }
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();

    if (pending) return;

    if (login === '' || password === '') {
      // Said under the empty field and focused there, rather than a press
      // that does nothing and says nothing.
      flushSync(() => setAttempted(true));
      focusFirstInvalid(form.current);

      return;
    }

    setPending(true);
    setError(null);

    try {
      const challenge = await authApi.login({ login, password });

      if (challenge !== null) {
        // Right password; the account wants its code now.
        setTicket(challenge);
        setPending(false);

        return;
      }

      router.replace(landing());
    } catch (caught) {
      setError(apiErrorMessage(caught));
      setPending(false);
    }
  };

  const submitCode = async (event: FormEvent) => {
    event.preventDefault();

    if (pending || ticket === null) return;

    if (code.trim().length < 6) {
      // The button stays pressable so that a short code is answered with why.
      flushSync(() => setCodeAttempted(true));
      focusFirstInvalid(event.currentTarget as HTMLElement);

      return;
    }

    setPending(true);
    setError(null);

    try {
      await authApi.loginSecondFactor(ticket, code.trim());
      router.replace(landing());
    } catch (caught) {
      setError(apiErrorMessage(caught));
      setPending(false);
    }
  };

  const google = async (credential: string) => {
    try {
      await authApi.googleSignIn(credential);
      router.replace(landing());
    } catch (caught) {
      setError(apiErrorMessage(caught));
    }
  };

  return (
    <AuthCard title={t('Sign in')} subtitle={t('Welcome back to Shifter.')}>
      {ticket !== null ? (
        <form onSubmit={submitCode} className="flex flex-col gap-3.5" noValidate>
          {error && <Alert>{error}</Alert>}

          <p className="field-hint">{t('Enter the six digits from your authenticator, or an eight-digit backup code.')}</p>

          <Field label={t('Two-factor code')} hideLabel error={codeError} required>
            {(control) => (
              <input
                {...control}
                className="field-input text-center !text-[1.3rem] tracking-[0.4em] tabular"
                inputMode="numeric"
                autoFocus
                maxLength={8}
                value={code}
                onChange={(event) => setCode(event.target.value.replace(/\D/g, ''))}
              />
            )}
          </Field>

          <button type="submit" className="btn btn-primary w-full" aria-disabled={pending || undefined}>
            {pending ? t('Signing in…') : t('Confirm')}
          </button>

          <button type="button" className="btn btn-quiet w-full" onClick={() => { setTicket(null); setCode(''); setCodeAttempted(false); }}>
            {t('Back')}
          </button>
        </form>
      ) : (
      <form ref={form} onSubmit={submit} className="flex flex-col gap-3.5" noValidate>
        {error && <Alert>{error}</Alert>}

        <Field label={t('Login')} error={loginError} required>
          {(control) => (
            <input
              {...control}
              className="field-input"
              type="text"
              autoComplete="username"
              value={login}
              onChange={(event) => setLogin(event.target.value)}
            />
          )}
        </Field>

        <Field label={t('Password')} error={passwordError} required>
          {(control) => (
            <span className="relative block">
              <input
                {...control}
                className="field-input !pr-16"
                type={peeking ? 'text' : 'password'}
                autoComplete="current-password"
                value={password}
                onChange={(event) => setPassword(event.target.value)}
              />
              {password !== '' && (
                <button
                  type="button"
                  tabIndex={-1}
                  className="absolute right-2 top-1/2 -translate-y-1/2 text-[0.78rem] font-semibold text-muted hover:text-ink"
                  onClick={() => setPeeking((was) => !was)}
                >
                  {peeking ? t('Hide') : t('Show')}
                </button>
              )}
            </span>
          )}
        </Field>

        {/* aria-disabled rather than disabled while the request is out: a
            disabled button drops the focus it holds onto the page, and after
            «Wrong login or password» the person would be nowhere in the form. */}
        <button type="submit" className="btn btn-primary mt-1 w-full" aria-disabled={pending || undefined}>
          {pending ? t('Signing in…') : t('Sign in')}
        </button>

        <GoogleButton onCredential={google} />

        <button type="button" className="btn w-full" onClick={() => void show()} disabled={showing}>
          {showing ? t('Setting the example up…') : t('Look around on an example')}
        </button>
        <p className="-mt-1 text-center text-[0.8rem] text-muted">
          {t('Half a year of invented work, yours for two days. Nothing to fill in.')}
        </p>

        <p className="text-center text-[0.85rem] text-muted">
          {t('No account yet?')}{' '}
          <Link href="/register" className="font-semibold text-(--accent-read) hover:underline">
            {t('Create one')}
          </Link>
        </p>
        <p className="text-center text-[0.82rem]">
          <Link href="/reset" className="text-muted hover:text-(--accent-read) hover:underline">
            {t('Forgot the password?')}
          </Link>
        </p>
      </form>
      )}
    </AuthCard>
  );
}

// The address is read when the form is sent, not while it is drawn: a form
// that asked for it while drawing would be left out of the page's HTML, and
// the build has no address to give it anyway.
export default function LoginPage() {
  return <LoginForm />;
}
