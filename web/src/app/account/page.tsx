'use client';

import { useEffect, useState } from 'react';

import { Profile, accountApi, authApi } from '@/lib/api/auth';
import { HttpError, api, apiErrorMessage, readSession } from '@/lib/api/http';
import { PASSWORD_HINT, PASSWORD_TOO_LONG } from '@/lib/auth/password';
import { passwordProblem } from '@/lib/auth/password-rules';
import { clientHeaders } from '@/lib/build';
import { useI18n } from '@/lib/i18n';
import { useTitle } from '@/lib/use-title';
import { useReveal } from '@/lib/fx';
import { Shell } from '@/components/layout/shell';
import { signOut } from '@/components/layout/sign-out';
import { offlineQueue } from '@/lib/store/offline';
import { DocumentsPanel } from '@/components/dashboard/documents-panel';
import { AvatarSection } from '@/components/account/avatar-section';
import { CardSection } from '@/components/account/card-section';
import { OutsideSection } from '@/components/account/outside-section';
import { ReferralSection } from '@/components/account/referral-section';
import { GoogleButton } from '@/components/auth/google-button';
import { Alert } from '@/components/ui/bits';
import { Icon } from '@/components/ui/icon';

export default function AccountPage() {
  return (
    <Shell>
      <Account />
    </Shell>
  );
}

/** Everything about the account rather than the calendar: who you are, how you sign in, and the two irreversible… */
function Account() {
  const revealHost = useReveal<HTMLDivElement>();
  const { t, lang } = useI18n();
  useTitle('Account');

  const [profile, setProfile] = useState<Profile | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [firstName, setFirstName] = useState('');
  const [lastName, setLastName] = useState('');
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [repeatPassword, setRepeatPassword] = useState('');
  const [confirmLogin, setConfirmLogin] = useState('');
  const [deletePassword, setDeletePassword] = useState('');

  useEffect(() => {
    void accountApi
      .get()
      .then((data) => {
        setProfile(data);
        setFirstName(data.first_name);
        setLastName(data.last_name ?? '');
      })
      .catch((caught) => setError(apiErrorMessage(caught)));
  }, []);

  const run = async (call: Promise<Profile>, message: string, after?: () => void) => {
    setBusy(true);
    setError(null);
    setSaved(null);

    try {
      setProfile(await call);
      setSaved(t(message));
      after?.();
    } catch (caught) {
      setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  const needsPassword = profile?.has_password === false;
  const passwordsMatch = newPassword.length > 0 && newPassword === repeatPassword;
  // The rule the server will hold the new password to, asked before the send.
  const passwordProblemNow = passwordProblem(newPassword);
  const canDelete = profile !== null && confirmLogin === profile.login;

  const memberSince =
    profile === null
      ? ''
      : // With the day, so the month is in the genitive: «с 1 декабря 2026 г.», never «с декабрь 2026 г.».
        new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'long', year: 'numeric' }).format(new Date(profile.created_at));

  return (
    /* Четырнадцать карточек в колонке 576 px давали три тысячи пикселей прокрутки, пока по бокам простаивало по… */
    <div ref={revealHost} className="mx-auto flex max-w-[1100px] flex-col gap-4">
      <h1 className="text-[1.3rem] font-bold tracking-tight">{t('Account')}</h1>

      {error && <Alert onDismiss={() => setError(null)}>{error}</Alert>}
      {saved && <Alert kind="good" onDismiss={() => setSaved(null)}>{saved}</Alert>}

      {profile !== null && (
        <div className="deck">
          {/* ==== Who you are ==== */}
          <section className="card reveal p-4">
            <h2 className="mb-1 text-[0.98rem] font-bold">{t('Who you are')}</h2>
            <p className="field-hint mb-3">
              {t('Signing in as')} <strong>{profile.login}</strong> · {t('Member since')} {memberSince}
            </p>

            <div className="grid grid-cols-2 gap-3">
              <label>
                <span className="field-label">{t('First name')}</span>
                <input className="field-input" autoComplete="given-name" maxLength={60} value={firstName} onChange={(event) => setFirstName(event.target.value)} />
              </label>
              <label>
                <span className="field-label">{t('Last name')}</span>
                <input className="field-input" autoComplete="family-name" maxLength={60} value={lastName} onChange={(event) => setLastName(event.target.value)} />
              </label>
            </div>

            <div className="mt-3 flex justify-end">
              <button
                type="button"
                className="btn btn-primary"
                disabled={busy || firstName.trim() === ''}
                onClick={() => void run(accountApi.update(firstName.trim(), lastName.trim() || null), 'Saved')}
              >
                {t('Save')}
              </button>
            </div>
          </section>

          {/* ==== How much rest counts as rest ==== */}
          <RestSection hours={profile.rest_hours} />

          {/* ==== The papers that gate a shift ==== */}
          <DocumentsPanel />

          {/* ==== The link to your own record ==== */}
          <CardSection />

          {/* ==== Password ==== */}
          <section className="card reveal p-4">
            <h2 className="mb-2 text-[0.98rem] font-bold">{t(needsPassword ? 'Set a password' : 'Change password')}</h2>

            {needsPassword ? (
              <p className="field-hint mb-2">{t('You sign in with Google. Add a password to get in without it.')}</p>
            ) : (
              <label className="mb-3 block">
                <span className="field-label">{t('Current password')}</span>
                <input
                  type="password"
                  autoComplete="current-password"
                  className="field-input"
                  value={currentPassword}
                  onChange={(event) => setCurrentPassword(event.target.value)}
                />
              </label>
            )}

            <div className="grid grid-cols-2 gap-3">
              <label>
                <span className="field-label">{t('New password')}</span>
                <input
                  type="password"
                  autoComplete="new-password"
                  className="field-input"
                  value={newPassword}
                  onChange={(event) => setNewPassword(event.target.value)}
                />
              </label>
              <label>
                <span className="field-label">{t('Repeat it')}</span>
                <input
                  type="password"
                  autoComplete="new-password"
                  className="field-input"
                  value={repeatPassword}
                  onChange={(event) => setRepeatPassword(event.target.value)}
                />
              </label>
            </div>
            <p className="field-hint mt-1">{t(PASSWORD_HINT)}</p>
            {/* Too short reads off the hint; too long would otherwise be a button that will not press and does not say why. */}
            {passwordProblemNow === 'long' && (
              <p className="mt-1 text-[0.85rem] text-danger-read">{t(PASSWORD_TOO_LONG)}</p>
            )}

            <div className="mt-3 flex justify-end">
              <button
                type="button"
                className="btn btn-primary"
                disabled={busy || !passwordsMatch || passwordProblemNow !== null}
                onClick={() =>
                  void run(
                    accountApi.changePassword(profile.has_password ? currentPassword : null, newPassword),
                    'Password changed. Other devices have been signed out.',
                    () => {
                      setCurrentPassword('');
                      setNewPassword('');
                      setRepeatPassword('');
                      // A new password unbinds the bot's chat as well; the card says so without a reload.
                      window.dispatchEvent(new Event(TELEGRAM_CHANGED));
                    },
                  )
                }
              >
                {t('Save')}
              </button>
            </div>
          </section>

          {/* ==== Sessions and Google ==== */}
          <section className="card reveal p-4">
            <h2 className="mb-2 text-[0.98rem] font-bold">{t('Sessions and sign-in')}</h2>

            <div className="mb-3 flex items-center gap-2 text-[0.9rem]">
              <span className="text-muted">Google:</span>
              {profile.google_linked ? (
                <>
                  <span className="chip chip-good">{t('Connected')}</span>
                  <button
                    type="button"
                    className="btn btn-quiet btn-sm"
                    disabled={busy || !profile.has_password}
                    title={profile.has_password ? undefined : t('Set a password first, or Google is the only way in.')}
                    onClick={() => void run(accountApi.unlinkGoogle(), 'Google disconnected')}
                  >
                    {t('Disconnect')}
                  </button>
                </>
              ) : (
                <span className="chip">{t('Not connected')}</span>
              )}
            </div>

            {!profile.google_linked && (
              <div className="mb-3">
                <GoogleButton onCredential={(credential) => void run(accountApi.linkGoogle(credential), 'Google connected')} />
              </div>
            )}

            <button
              type="button"
              className="btn w-full"
              disabled={busy}
              onClick={() => {
                setBusy(true);

                void signOut('everywhere')
                  .then((how) => {
                    if (how === 'asked') setBusy(false);
                  })
                  .catch((caught) => {
                    setError(apiErrorMessage(caught));
                    setBusy(false);
                  });
              }}
            >
              <Icon name="logout" size={14} />
              {t('Sign out everywhere')}
            </button>
          </section>

          <AvatarSection
            name={`${profile.first_name} ${profile.last_name ?? ''}`}
            kind={profile.avatar_kind}
            data={profile.avatar_data}
            email={profile.email}
            onChanged={() => void accountApi.get().then(setProfile).catch(() => undefined)}
          />

          <LetterSection email={profile.email} on={profile.monthly_letter} />

          <OutsideSection />

          <ReferralSection />

          <FeedSection />

          <TwoFactorSection hasPassword={profile.has_password} on={profile.two_factor} />

          <SessionsSection />

          <TelegramSection />

          <ExportSection />

          {/* ==== Danger ==== */}
          <section className="card reveal !border-danger/40 p-4">
            <h2 className="mb-1 text-[0.98rem] font-bold text-danger-read">{t('Delete the account')}</h2>
            <p className="field-hint mb-3">{t('Everything goes: days, shifts, places, history. There is no way back.')}</p>

            <div className="grid gap-3 sm:grid-cols-2">
              <label>
                <span className="field-label">{t('Type your login to confirm')}</span>
                <input className="field-input" value={confirmLogin} placeholder={profile.login} onChange={(event) => setConfirmLogin(event.target.value)} />
              </label>
              {profile.has_password && (
                <label>
                  <span className="field-label">{t('Password')}</span>
                  <input
                    type="password"
                    className="field-input"
                    value={deletePassword}
                    onChange={(event) => setDeletePassword(event.target.value)}
                  />
                </label>
              )}
            </div>

            <div className="mt-3 flex justify-end">
              <button
                type="button"
                className="btn btn-danger !border-danger/40"
                disabled={busy || !canDelete}
                onClick={() => {
                  setBusy(true);
                  setError(null);

                  void accountApi
                    .remove(profile.has_password ? deletePassword : null, confirmLogin)
                    .then(async () => {
                      // The account is gone, and with it whatever of it was
                      // waiting on this device to be sent.
                      await offlineQueue.forget();
                      await authApi.logout();
                      location.assign('/login');
                    })
                    .catch((caught) => {
                      setError(apiErrorMessage(caught));
                      setBusy(false);
                    });
                }}
              >
                <Icon name="trash" size={14} />
                {t('Delete for good')}
              </button>
            </div>
          </section>
        </div>
      )}
    </div>
  );
}

/** The calendar-subscription block: one secret URL that Google or Apple Calendar polls on its own. */
function FeedSection() {
  const { t } = useI18n();
  const [token, setToken] = useState<string | null>(null);
  const [loaded, setLoaded] = useState(false);
  const [copied, setCopied] = useState(false);

  useEffect(() => {
    void api<{ token: string | null }>('/shifter/v1/feed')
      .then((response) => setToken(response.token))
      .catch(() => undefined)
      .finally(() => setLoaded(true));
  }, []);

  if (!loaded) return null;

  const url = token === null ? null : `${location.origin}/feed/${token}.ics`;

  const rotate = () =>
    void api<{ token: string }>('/shifter/v1/feed', { method: 'POST' }).then((response) =>
      setToken(response.token),
    );

  return (
    <section className="card reveal p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">{t('Calendar subscription')}</h2>
      <p className="field-hint mb-3">
        {t('Your shifts appear in Google or Apple Calendar by themselves. Times and names travel; money never does.')}
      </p>

      {url === null ? (
        <button type="button" className="btn btn-primary" onClick={rotate}>
          {t('Turn the feed on')}
        </button>
      ) : (
        <>
          <div className="flex items-center gap-1.5">
            <input
              readOnly
              className="field-input flex-1 !text-[0.78rem] tabular"
              aria-label={t('Your link')}
              value={url}
              onFocus={(e) => e.target.select()}
            />
            <button
              type="button"
              aria-label={t('Copy the link')}
              className="btn btn-sm"
              onClick={() => {
                void navigator.clipboard.writeText(url);
                setCopied(true);
                setTimeout(() => setCopied(false), 2000);
              }}
            >
              <Icon name={copied ? 'check' : 'copy'} size={13} />
            </button>
          </div>
          <div className="mt-2 flex gap-1.5">
            <button
              type="button"
              className="btn btn-sm"
              onClick={() => {
                if (window.confirm(t('A new link locks the old one out. Calendars subscribed to it stop updating.'))) rotate();
              }}
            >
              {t('New link')}
            </button>
            <button
              type="button"
              className="btn btn-sm !text-danger-read"
              onClick={() => {
                if (window.confirm(t('Turn the feed off? Subscribed calendars go stale.'))) {
                  void api('/shifter/v1/feed', { method: 'DELETE' }).then(() => setToken(null));
                }
              }}
            >
              {t('Turn off')}
            </button>
          </div>
        </>
      )}
    </section>
  );
}

/** The walk-out button: the whole account as one ZIP, no questions asked. */
function ExportSection() {
  const { t } = useI18n();
  const [busy, setBusy] = useState(false);

  const download = async () => {
    setBusy(true);

    try {
      const response = await fetch('/shifter/v1/account/export', {
        headers: { Authorization: `Bearer ${readSession()?.access_token ?? ''}`, ...clientHeaders() },
      });

      if (!response.ok) return;

      const blob = await response.blob();
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');

      link.href = url;
      link.download = `shifter-export-${new Date().toISOString().slice(0, 10)}.zip`;
      link.click();
      URL.revokeObjectURL(url);
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="card reveal p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">{t('Your data')}</h2>
      <p className="field-hint mb-3">
        {t('One archive with everything: every day as JSON, the ledger as CSV. Yours to keep, any day.')}
      </p>
      <button type="button" className="btn" disabled={busy} onClick={() => void download()}>
        <Icon name="download" size={14} />
        {busy ? '…' : t('Download everything')}
      </button>
    </section>
  );
}

/** The month's letter. */
function LetterSection({ email, on }: { email: string | null; on: boolean }) {
  const { t } = useI18n();

  const [wanted, setWanted] = useState(on);
  const [error, setError] = useState<string | null>(null);

  return (
    <section className="card reveal p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">{t('The month in a letter')}</h2>
      <p className="field-hint mb-3">
        {t('Once a month, after the month has ended, when its figures are final. Nothing in it you cannot see in the app.')}
      </p>

      {email === null ? (
        <p className="field-hint">{t('Add an address above and this can be switched on.')}</p>
      ) : (
        <label className="flex items-center gap-2">
          <input
            type="checkbox"
            checked={wanted}
            onChange={(event) => {
              const next = event.target.checked;

              setWanted(next);
              setError(null);

              void accountApi.setLetter(next).catch((caught) => {
                setWanted(!next);
                setError(apiErrorMessage(caught));
              });
            }}
          />
          <span className="text-[0.9rem]">
            {t('Send it to')} {email}
          </span>
        </label>
      )}

      {error !== null && <Alert kind="error">{error}</Alert>}

      {/* Said before somebody subscribes, not after: every letter carries one
          link that stops them, with no sign-in. */}
      <p className="field-hint mt-2">{t('Every letter has one link that stops them.')}</p>
    </section>
  );
}

/** The second lock on the door. */
function TwoFactorSection({ hasPassword, on }: { hasPassword: boolean; on: boolean }) {
  const { t } = useI18n();
  const [stage, setStage] = useState<'idle' | 'setup' | 'backup'>('idle');
  const [qr, setQr] = useState<string | null>(null);
  const [secret, setSecret] = useState('');
  const [code, setCode] = useState('');
  const [backups, setBackups] = useState<string[]>([]);
  const [enabled, setEnabled] = useState<boolean | null>(on);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  // The profile says whether it is on, so nothing here has to find out by trying to switch it on and reading the…
  const begin = async () => {
    setBusy(true);
    setError(null);

    try {
      const response = await authApi.twoFactorSetup();
      const { toDataURL } = await import('qrcode');

      setSecret(response.secret);
      setQr(await toDataURL(response.otpauth_url, { margin: 1, width: 196 }));
      setStage('setup');
      setEnabled(false);
    } catch (caught) {
      if (caught instanceof HttpError && caught.status === 409) setEnabled(true);
      else setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  const enable = async () => {
    setBusy(true);
    setError(null);

    try {
      const response = await authApi.twoFactorEnable(code.trim());

      setBackups(response.backup_codes);
      setStage('backup');
      setEnabled(true);
      setCode('');
    } catch (caught) {
      setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  const disable = async () => {
    setBusy(true);
    setError(null);

    try {
      await authApi.twoFactorDisable(code.trim());
      setEnabled(false);
      setStage('idle');
      setCode('');
    } catch (caught) {
      setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  if (!hasPassword) return null;

  return (
    <section className="card reveal p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">{t('Two-factor sign-in')}</h2>
      <p className="field-hint mb-3">
        {t('A rotating code from your phone on top of the password. Backup codes cover a lost phone.')}
      </p>

      {error !== null && <p className="mb-2 text-[0.85rem] text-danger-read">{error}</p>}

      {stage === 'idle' && enabled !== true && (
        <button type="button" className="btn" disabled={busy} onClick={() => void begin()}>
          {t('Turn it on')}
        </button>
      )}

      {enabled === true && stage === 'idle' && (
        <div className="flex flex-wrap items-center gap-2">
          <span className="chip chip-good">{t('On')}</span>
          <input
            className="field-input !w-32 text-center tabular"
            inputMode="numeric"
            placeholder={t('code')}
            aria-label={t('Two-factor code')}
            maxLength={8}
            value={code}
            onChange={(event) => setCode(event.target.value.replace(/\D/g, ''))}
          />
          <button type="button" className="btn btn-sm !text-danger-read" disabled={busy || code.length < 6} onClick={() => void disable()}>
            {t('Turn off')}
          </button>
        </div>
      )}

      {stage === 'setup' && (
        <div className="flex flex-wrap items-start gap-4">
          {qr !== null && (
            // A data: URL made in the browser: there is nothing for next/image to
            // fetch or resize, and the export serves images as they are.
            // eslint-disable-next-line @next/next/no-img-element
            <img src={qr} alt={t('QR for the authenticator')} className="rounded-(--radius) bg-white p-1.5" />
          )}
          <div className="min-w-0 flex-1">
            <p className="field-hint mb-1">{t('Scan with any authenticator, or paste the secret:')}</p>
            <code className="mb-3 block break-all rounded-(--radius) border border-border bg-surface-2 px-2 py-1 text-[0.75rem] tabular">
              {secret}
            </code>
            <div className="flex items-center gap-1.5">
              <input
                className="field-input !w-36 text-center !text-[1.05rem] tracking-[0.3em] tabular"
                inputMode="numeric"
                placeholder="000000"
                aria-label={t('Two-factor code')}
                maxLength={6}
                value={code}
                onChange={(event) => setCode(event.target.value.replace(/\D/g, ''))}
              />
              <button type="button" className="btn btn-primary" disabled={busy || code.length !== 6} onClick={() => void enable()}>
                {t('Confirm')}
              </button>
            </div>
          </div>
        </div>
      )}

      {stage === 'backup' && (
        <div>
          <p className="mb-2 flex items-center gap-1.5 text-[0.9rem] font-semibold text-good-read"><Icon name="check" size={14} />{t('Two-factor is on. Keep these backup codes somewhere safe:')}</p>
          <div className="mb-2 grid grid-cols-2 gap-1.5 sm:grid-cols-4">
            {backups.map((backup) => (
              <code key={backup} className="rounded-(--radius) border border-border bg-surface-2 px-2 py-1 text-center text-[0.85rem] tabular">
                {backup}
              </code>
            ))}
          </div>
          <button
            type="button"
            className="btn btn-sm"
            onClick={() => void navigator.clipboard.writeText(backups.join('\n'))}
          >
            <Icon name="copy" size={13} />
            {t('Copy')}
          </button>
          <button type="button" className="btn btn-quiet btn-sm ml-1.5" onClick={() => setStage('idle')}>
            {t('Done')}
          </button>
        </div>
      )}
    </section>
  );
}

/** Said by whatever on this page makes the server unbind the chat, so the Telegram card reads its status again. */
const TELEGRAM_CHANGED = 'shifter:telegram-changed';

interface TelegramStatus {
  linked: boolean;
  bot: string;
  /** The @username or name of the bound chat; absent from a server older than this page, null for a chat bound before it was kept. */
  chat?: string | null;
  linked_at?: string | null;
}

/** The bot bridge: a code carried from here to the chat, by the bot link or by hand. */
function TelegramSection() {
  const { t, lang } = useI18n();
  const [state, setState] = useState<TelegramStatus | null | 'off'>(null);
  const [code, setCode] = useState<{ code: string; start: string } | null>(null);

  useEffect(() => {
    const read = () =>
      void api<TelegramStatus>('/shifter/v1/telegram')
        .then(setState)
        .catch(() => setState('off'));

    read();
    window.addEventListener(TELEGRAM_CHANGED, read);

    return () => window.removeEventListener(TELEGRAM_CHANGED, read);
  }, []);

  // While a code is on screen, the page watches for the chat to bind, so it
  // says which chat it was without a reload. A code lives five minutes, and
  // the watching stops with it.
  useEffect(() => {
    if (code === null) return;

    const started = Date.now();
    const timer = window.setInterval(() => {
      if (Date.now() - started > 5 * 60_000) {
        window.clearInterval(timer);
        return;
      }

      void api<TelegramStatus>('/shifter/v1/telegram')
        .then((status) => {
          if (!status.linked) return;
          window.clearInterval(timer);
          setState(status);
          setCode(null);
        })
        .catch(() => undefined);
    }, 3000);

    return () => window.clearInterval(timer);
  }, [code]);

  if (state === null || state === 'off') return null;

  const issue = () =>
    // The bot answers the chat in the language this page reads.
    void api<{ code: string; start?: string; bot: string }>('/shifter/v1/telegram/link-code', {
      method: 'POST',
      body: { language: lang },
    }).then((response) => setCode({ code: response.code, start: response.start ?? response.code }));

  const since = state.linked_at
    ? new Date(state.linked_at).toLocaleDateString(lang, { day: 'numeric', month: 'short', year: 'numeric' })
    : null;

  return (
    <section className="card reveal p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">Telegram</h2>
      <p className="field-hint mb-3">
        {t('«сегодня», «завтра», «неделя», «месяц», «зарплата», «начал», «закончил», «/tz <зона>» — the calendar answers in the chat.')}
      </p>

      {state.linked ? (
        <div className="flex flex-wrap items-center gap-2">
          <span className="chip chip-good">{t('Linked')}</span>
          {(state.chat || since) && (
            <span className="field-hint">{[state.chat, since].filter(Boolean).join(' · ')}</span>
          )}
          <button
            type="button"
            className="btn btn-sm !text-danger-read"
            onClick={() =>
              void api('/shifter/v1/telegram', { method: 'DELETE' }).then(() =>
                setState({ ...state, linked: false, chat: null, linked_at: null }),
              )
            }
          >
            {t('Unlink')}
          </button>
        </div>
      ) : code === null ? (
        <button type="button" className="btn" onClick={issue}>
          {t('Link the chat')}
        </button>
      ) : (
        <div className="flex flex-wrap items-center gap-2">
          <span className="field-hint">{t('Send this code to the bot within five minutes:')}</span>
          <code className="rounded-(--radius) border border-border bg-surface-2 px-2.5 py-1 text-[1.1rem] font-bold tracking-[0.25em] tabular">
            {code.code}
          </code>
          {state.bot !== '' && (
            <a
              className="btn btn-sm"
              href={`https://t.me/${state.bot}?start=${code.start}`}
              target="_blank"
              rel="noreferrer"
            >
              {t('Open the bot')}
            </a>
          )}
        </div>
      )}
    </section>
  );
}

interface SessionRow {
  id: number;
  created_at: string;
  expires_at: string;
  user_agent: string | null;
}

/** "Chrome on a Mac, ×214, last Tuesday" — the keys out there, grouped. */
function SessionsSection() {
  const { t, lang } = useI18n();
  const [rows, setRows] = useState<SessionRow[] | null>(null);
  const [showAll, setShowAll] = useState(false);
  const [clearing, setClearing] = useState<string | null>(null);

  const refresh = () =>
    void api<{ sessions: SessionRow[] }>('/shifter/v1/account/sessions')
      .then((response) => setRows(response.sessions))
      .catch(() => setRows([]));

  useEffect(refresh, []);

  if (rows === null || rows.length === 0) return null;

  const describe = (agent: string | null): string => {
    if (agent === null) return t('Unknown device');

    const browser = /Edg\//.test(agent)
      ? 'Edge'
      : /OPR\//.test(agent)
        ? 'Opera'
        : /Firefox\//.test(agent)
          ? 'Firefox'
          : /Chrome\//.test(agent)
            ? 'Chrome'
            : /Safari\//.test(agent)
              ? 'Safari'
              : t('Browser');
    const os = /iPhone|iPad/.test(agent)
      ? 'iOS'
      : /Android/.test(agent)
        ? 'Android'
        : /Mac OS X/.test(agent)
          ? 'macOS'
          : /Windows/.test(agent)
            ? 'Windows'
            : /Linux/.test(agent)
              ? 'Linux'
              : '';

    return os === '' ? browser : `${browser} · ${os}`;
  };

  const groups = [...rows
    .reduce((map, row) => {
      const name = describe(row.user_agent);
      const group = map.get(name) ?? { name, ids: [] as number[], latest: '' };

      group.ids.push(row.id);
      if (row.created_at > group.latest) group.latest = row.created_at;

      return map.set(name, group);
    }, new Map<string, { name: string; ids: number[]; latest: string }>())
    .values()]
    .sort((one, two) => two.latest.localeCompare(one.latest));

  const shown = showAll ? groups : groups.slice(0, 6);

  const throwOut = async (group: { name: string; ids: number[] }) => {
    setClearing(group.name);

    // One by one, deliberately: half thrown out is still progress if the
    // network dies, and refresh() will show exactly what is left.
    for (const id of group.ids) {
      await api(`/shifter/v1/account/sessions/${id}`, { method: 'DELETE' }).catch(() => undefined);
    }

    setClearing(null);
    refresh();
  };

  return (
    <section className="card reveal p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">{t('Devices holding a key')}</h2>
      <p className="field-hint mb-3">{t('Every signed-in session. Throw one out and it is signed out on its next breath.')}</p>
      <ul className="flex flex-col gap-1.5">
        {shown.map((group) => (
          <li key={group.name} className="flex flex-wrap items-center gap-2 rounded-(--radius) border border-border px-2.5 py-1.5 text-[0.85rem]">
            <span className="min-w-0 flex-1">
              <span className="block font-semibold">
                {group.name}
                {group.ids.length > 1 && <span className="ml-1.5 text-[0.75rem] font-normal text-faint tabular">×{group.ids.length}</span>}
              </span>
              <span className="field-hint tabular">
                {t('last')}{' '}
                {new Date(group.latest).toLocaleDateString(lang, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' })}
              </span>
            </span>
            <button
              type="button"
              className="btn btn-quiet btn-sm !text-danger-read"
              disabled={clearing !== null}
              onClick={() => void throwOut(group)}
            >
              {clearing === group.name ? t('Throwing out…') : group.ids.length > 1 ? `${t('Sign out')} ×${group.ids.length}` : t('Sign out')}
            </button>
          </li>
        ))}
      </ul>
      {groups.length > 6 && (
        <button type="button" className="btn btn-quiet btn-sm mt-2" onClick={() => setShowAll((was) => !was)}>
          {showAll ? t('Fewer') : `${t('Show all')} (${groups.length})`}
        </button>
      )}
    </section>
  );
}

/** How long between shifts counts as enough. */
function RestSection({ hours }: { hours: number }) {
  const { t } = useI18n();
  const [value, setValue] = useState(hours);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  const save = async (next: number) => {
    setBusy(true);
    setError(null);

    try {
      await accountApi.setRest(next);
      setValue(next);
      setSaved(true);
    } catch (caught) {
      setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="card reveal p-4">
      <h2 className="mb-1 text-[0.98rem] font-bold">{t('Rest between shifts')}</h2>
      <p className="field-hint mb-3">
        {t('Closing at two and opening at eight. The brief counts them and says how short the shortest was.')}
      </p>

      {error && <Alert onDismiss={() => setError(null)}>{error}</Alert>}

      <div className="flex flex-wrap items-center gap-1.5">
        {[8, 10, 11, 12, 14].map((option) => (
          <button
            key={option}
            type="button"
            className={`btn btn-sm ${value === option ? 'btn-primary' : ''}`}
            disabled={busy}
            aria-pressed={value === option}
            onClick={() => void save(option)}
          >
            {option} {t('h')}
          </button>
        ))}
        {saved && <span className="field-hint !text-good-read">{t('Saved')}</span>}
      </div>

      <p className="field-hint mt-2">
        {value === 11
          ? t('Eleven hours is the EU daily rest rule.')
          : t('Your own line, not the law’s.')}
      </p>
    </section>
  );
}

