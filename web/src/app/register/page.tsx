'use client';

import Link from 'next/link';
import { useRouter } from 'next/navigation';
import { FormEvent, useRef, useState } from 'react';
import { flushSync } from 'react-dom';

import { authApi } from '@/lib/api/auth';
import { HttpError, apiErrorMessage } from '@/lib/api/http';
import { PASSWORD_HINT } from '@/lib/auth/password';
import { registerProblems, type RegisterField } from '@/lib/auth/register-form';
import { signUpNames } from '@/lib/auth/signup-names';
import { useI18n } from '@/lib/i18n';
import { useTitle } from '@/lib/use-title';
import { AuthCard } from '@/components/auth/auth-card';
import { GoogleButton } from '@/components/auth/google-button';
import { Alert } from '@/components/ui/bits';
import { Field, focusFirstInvalid } from '@/components/ui/field';

/** The server's code for a login somebody already has. */
const LOGIN_TAKEN = 'auth.login_taken';

export default function RegisterPage() {
  const router = useRouter();
  const { t } = useI18n();
  useTitle('Create an account');

  const [form, setForm] = useState({ login: '', password: '', first_name: '', last_name: '' });
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<string | null>(null);
  /** Fields somebody has been in and left; an empty one says so only after that, or after a press of the button. */
  const [touched, setTouched] = useState<Partial<Record<RegisterField, boolean>>>({});
  const [attempted, setAttempted] = useState(false);
  /** A login the server said somebody already has: said under the field, until it is changed. */
  const [taken, setTaken] = useState<string | null>(null);
  const formRef = useRef<HTMLFormElement>(null);

  // The same rules the server holds sign-up to, each said under its own field.
  const problems = registerProblems(form);

  /** A field's complaint, once it is fair to make: typed into, left, or the form sent. */
  const errorFor = (key: RegisterField): string | null => {
    if (key === 'login' && taken !== null && form.login === taken) return t('This login is taken. Choose another, or sign in.');

    const problem = problems[key];

    if (problem === undefined) return null;

    return attempted || touched[key] || form[key] !== '' ? t(problem) : null;
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();

    if (pending) return;

    if (Object.keys(problems).length > 0) {
      // The button is never greyed out with nothing said: a press shows every
      // complaint under its field and puts the cursor in the first.
      flushSync(() => setAttempted(true));
      focusFirstInvalid(formRef.current);

      return;
    }

    setPending(true);
    setError(null);

    try {
      await authApi.register({
        login: form.login,
        password: form.password,
        ...signUpNames(form.first_name, form.last_name),
        // The invite that brought them, if any: read at submit so a refresh
        // on the way through the form cannot lose it.
        referral: new URLSearchParams(window.location.search).get('ref'),
      });
      router.replace('/dashboard');
    } catch (caught) {
      setPending(false);

      if (caught instanceof HttpError && caught.code === LOGIN_TAKEN) {
        // Said where it can be fixed, not as an English sentence over the form.
        flushSync(() => setTaken(form.login));
        focusFirstInvalid(formRef.current);

        return;
      }

      setError(apiErrorMessage(caught));
    }
  };

  const google = async (credential: string) => {
    try {
      await authApi.googleSignIn(credential);
      router.replace('/dashboard');
    } catch (caught) {
      setError(apiErrorMessage(caught));
    }
  };

  const bind = (key: RegisterField) => ({
    value: form[key],
    onChange: (event: React.ChangeEvent<HTMLInputElement>) =>
      setForm((current) => ({ ...current, [key]: event.target.value })),
    onBlur: () => setTouched((current) => (current[key] ? current : { ...current, [key]: true })),
  });

  return (
    <AuthCard title={t('Create an account')} subtitle={t('Your shifts, counted properly.')}>
      <form ref={formRef} onSubmit={submit} className="flex flex-col gap-3.5" noValidate>
        {error && <Alert>{error}</Alert>}

        <div className="grid grid-cols-2 gap-3">
          <Field label={t('First name')} error={errorFor('first_name')} required>
            {(control) => (
              <input {...control} className="field-input" type="text" autoComplete="given-name" maxLength={60} {...bind('first_name')} />
            )}
          </Field>
          <Field label={t('Last name')} note={t('optional')} error={errorFor('last_name')}>
            {(control) => (
              <input {...control} className="field-input" type="text" autoComplete="family-name" maxLength={60} {...bind('last_name')} />
            )}
          </Field>
        </div>

        <Field label={t('Login')} hint={t('4–20 characters: Latin letters, digits and @ . _ -')} error={errorFor('login')} required>
          {(control) => (
            <input {...control} className="field-input" type="text" autoComplete="username" {...bind('login')} />
          )}
        </Field>

        <Field label={t('Password')} hint={t(PASSWORD_HINT)} error={errorFor('password')} required>
          {(control) => (
            <input {...control} className="field-input" type="password" autoComplete="new-password" {...bind('password')} />
          )}
        </Field>

        {/* Not disabled while the request is out: that drops the focus onto
            the page, and a refusal would leave the person nowhere in the form. */}
        <button type="submit" className="btn btn-primary mt-1 w-full" aria-disabled={pending || undefined}>
          {pending ? t('Creating…') : t('Create account')}
        </button>

        <GoogleButton onCredential={google} />

        <p className="text-center text-[0.85rem] text-muted">
          {t('Already have an account?')}{' '}
          <Link href="/login" className="font-semibold text-(--accent-read) hover:underline">
            {t('Sign in')}
          </Link>
        </p>
      </form>
    </AuthCard>
  );
}
