'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';

import { accountApi } from '@/lib/api/auth';
import { apiErrorMessage } from '@/lib/api/http';
import { JoinRequest, plannerApi, Team, teamApi, TeamMember, Waiting } from '@/lib/api/team';
import { useI18n } from '@/lib/i18n';
import { useReveal } from '@/lib/fx';
import { Shell } from '@/components/layout/shell';
import { Alert } from '@/components/ui/bits';
import { SkeletonRows } from '@/components/ui/skeleton';
import { Icon } from '@/components/ui/icon';
import { actionsFor } from '@/lib/team-admin';
import { useTitle } from '@/lib/use-title';

export default function TeamPage() {
  return (
    <Shell>
      <TeamAdmin />
    </Shell>
  );
}

/** When a code stops working, in the reader's own way of writing a date. */
const until = (iso: string, lang: string) =>
  new Date(iso).toLocaleString(lang, { day: 'numeric', month: 'long', hour: '2-digit', minute: '2-digit' });

/** Team membership: create, join, invite, rename, take people out, hand on, leave, delete. */
function TeamAdmin() {
  const revealHost = useReveal<HTMLDivElement>();
  const { t, n, lang } = useI18n();

  useTitle('Team');

  const [teams, setTeams] = useState<Team[]>([]);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);

  // Null while unknown, so the prompt never flashes at somebody who already
  // has it on.
  const [twoFactor, setTwoFactor] = useState<boolean | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [newName, setNewName] = useState('');
  const [joinCode, setJoinCode] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [copied, setCopied] = useState<number | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  // The teams you are waiting to be let into, and, for teams you can let
  // people into, who is waiting at the door.
  const [waiting, setWaiting] = useState<Waiting[]>([]);
  const [requests, setRequests] = useState<Record<number, JoinRequest[]>>({});

  // Who is in each team, and what the reader may do about each of them.
  const [members, setMembers] = useState<Record<number, TeamMember[]>>({});
  const [names, setNames] = useState<Record<number, string>>({});

  const load = () =>
    void teamApi
      .list()
      .then(async (list) => {
        setTeams(list);

        const asked = list.filter((team) => (team.join_requests ?? 0) > 0);
        // One that fails — a manager made an ordinary member a moment ago —
        // is one empty list, not a page without its teams.
        const lists = await Promise.all(
          asked.map((team) => teamApi.requests(team.id).catch((): JoinRequest[] => [])),
        );

        setRequests(Object.fromEntries(asked.map((team, at) => [team.id, lists[at]])));

        // A server from before the list existed is a team without one, not an error.
        const people = await Promise.all(
          list.map((team) => teamApi.members(team.id).catch((): TeamMember[] => [])),
        );

        setMembers(Object.fromEntries(list.map((team, at) => [team.id, people[at]])));

        // A server from before the door existed has no such list; that is
        // nobody waiting, not an error worth showing.
        setWaiting(await teamApi.waiting().catch(() => []));
      })
      .catch((caught) => setError(apiErrorMessage(caught)))
      .finally(() => setLoading(false));

  useEffect(load, []);

  useEffect(() => {
    void accountApi
      .get()
      .then((profile) => setTwoFactor(profile.two_factor))
      // Silence rather than a nag on a failed request: an unanswered question
      // is not a "no".
      .catch(() => setTwoFactor(true));
  }, []);

  const run = async (call: Promise<unknown>, after?: () => void) => {
    setBusy(true);
    setError(null);

    try {
      await call;
      after?.();
      load();
    } catch (caught) {
      setError(apiErrorMessage(caught));
    } finally {
      setBusy(false);
    }
  };

  const leave = (team: Team) => {
    const question = !team.is_owner
      ? t('Leave this team?')
      : team.member_count > 1
        ? t('You own this team. Leaving hands it to a manager, or else to whoever has been in it longest. Continue?')
        : t('Nobody else is in this team, so leaving deletes it. Continue?');

    if (!window.confirm(question)) return;

    void run(teamApi.leave(team.id));
  };

  const remove = (team: Team) => {
    if (!window.confirm(t('Delete this team for everybody in it? The rota, the board and the requests go with it.')))
      return;

    void run(teamApi.remove(team.id));
  };

  const takeOut = (team: Team, member: TeamMember) => {
    if (!window.confirm(`${member.display_name}: ${t('take them out of the team? The invite code changes too.')}`))
      return;

    void run(teamApi.removeMember(team.id, member.user_id));
  };

  const handOver = (team: Team, member: TeamMember) => {
    if (!window.confirm(`${member.display_name}: ${t('hand the team over? You stay in it, as an ordinary member.')}`))
      return;

    void run(teamApi.handOver(team.id, member.user_id));
  };

  const copyCode = async (team: Team) => {
    if (!team.invite_code) return;

    try {
      await navigator.clipboard.writeText(team.invite_code);
      setCopied(team.id);
      setTimeout(() => setCopied(null), 2000);
    } catch {
      // Clipboard access can be refused; the code is on screen to read anyway.
    }
  };

  return (
    <div ref={revealHost} className="mx-auto flex max-w-2xl flex-col gap-4">
      <h1 className="text-[1.3rem] font-bold tracking-tight">{t('Team')}</h1>

      {error && <Alert onDismiss={() => setError(null)}>{error}</Alert>}
      {notice && (
        <Alert kind="info" onDismiss={() => setNotice(null)}>
          {notice}
        </Alert>
      )}

      {/* ==== Waiting to be let in ==== */}
      {waiting.map((row) => (
        <section key={`waiting-${row.team_id}`} className="card reveal flex flex-wrap items-center gap-2 p-4">
          <span className="text-[0.92rem]">
            {t('Waiting to be let into')} <b>{row.team_name}</b>
          </span>
          <button
            type="button"
            className="btn btn-quiet btn-sm ml-auto"
            disabled={busy}
            onClick={() => void run(teamApi.leave(row.team_id))}
          >
            {t('Take the request back')}
          </button>
        </section>
      ))}

      {/* ==== Your teams ==== */}
      {loading ? (
        <SkeletonRows rows={2} height="9rem" />
      ) : (
        teams.map((team) => (
          <section key={team.id} className="card reveal p-4">
            <div className="flex flex-wrap items-center gap-2">
              <h2 className="text-[1.05rem] font-bold">{team.name}</h2>
              <span className="chip">
                {n(team.member_count, 'people')}
              </span>
              {team.is_owner && <span className="chip chip-accent">{t('owner')}</span>}
              <span className="ml-auto flex gap-1.5">
                <Link href="/schedule" className="btn btn-sm">
                  <Icon name="calendar" size={13} />
                  {t('Open the rota')}
                </Link>
                <button type="button" className="btn btn-quiet btn-sm" disabled={busy} onClick={() => leave(team)}>
                  {t('Leave the team')}
                </button>
                {team.is_owner && (
                  <button type="button" className="btn btn-quiet btn-sm btn-danger" disabled={busy} onClick={() => remove(team)}>
                    {t('Delete team')}
                  </button>
                )}
              </span>
            </div>

            {team.is_owner && (
              <div className="mt-3 flex gap-2">
                <input
                  className="field-input flex-1"
                  maxLength={40}
                  value={names[team.id] ?? team.name}
                  onChange={(event) => setNames({ ...names, [team.id]: event.target.value })}
                  aria-label={t('Team name')}
                />
                <button
                  type="button"
                  className="btn btn-sm"
                  disabled={busy || (names[team.id] ?? team.name).trim() === '' || (names[team.id] ?? team.name).trim() === team.name}
                  onClick={() =>
                    void run(teamApi.rename(team.id, (names[team.id] ?? team.name).trim()), () =>
                      setNames((drafts) => {
                        const rest = { ...drafts };
                        delete rest[team.id];
                        return rest;
                      }),
                    )
                  }
                >
                  {t('Rename')}
                </button>
              </div>
            )}

            {(members[team.id] ?? []).length > 0 && (
              <div className="mt-3 flex flex-col gap-1.5">
                <span className="field-label">{t('In the team')}</span>
                {members[team.id].map((member) => {
                  const can = actionsFor(member, team.is_owner);

                  return (
                    <div key={member.user_id} className="flex flex-wrap items-center gap-2 text-[0.88rem]">
                      <span className="h-2.5 w-2.5 shrink-0 rounded-full" style={{ background: member.colour }} />
                      <span>{member.display_name}</span>
                      {member.is_you && <span className="chip">{t('you')}</span>}
                      {member.is_owner && <span className="chip chip-accent">{t('owner')}</span>}
                      {!member.is_owner && member.is_manager && <span className="chip">{t('manager')}</span>}
                      <span className="ml-auto flex flex-wrap gap-1.5">
                        {can.manager && (
                          <button
                            type="button"
                            className="btn btn-quiet btn-sm"
                            disabled={busy}
                            onClick={() => void run(plannerApi.setManager(team.id, member.user_id, !member.is_manager))}
                          >
                            {t(member.is_manager ? 'Take the board away' : 'Make a manager')}
                          </button>
                        )}
                        {can.handOver && (
                          <button
                            type="button"
                            className="btn btn-quiet btn-sm"
                            disabled={busy}
                            onClick={() => handOver(team, member)}
                          >
                            {t('Hand the team over')}
                          </button>
                        )}
                        {can.remove && (
                          <button
                            type="button"
                            className="btn btn-quiet btn-sm btn-danger"
                            disabled={busy}
                            onClick={() => takeOut(team, member)}
                          >
                            {t('Take out')}
                          </button>
                        )}
                      </span>
                    </div>
                  );
                })}
              </div>
            )}

            {team.invite_code && (
              <div className="mt-3 flex flex-wrap items-center gap-2">
                <span className="field-hint">{t('Invite code')}:</span>
                <code className="rounded-(--radius) border border-border bg-surface-2 px-2.5 py-1 text-[1rem] font-bold tracking-[0.2em]">
                  {team.invite_code}
                </code>
                <button type="button" className="btn btn-sm" onClick={() => void copyCode(team)}>
                  <Icon name="copy" size={13} />
                  {t(copied === team.id ? 'Copied' : 'Copy')}
                </button>
                <button
                  type="button"
                  className="btn btn-sm"
                  onClick={() => {
                    void navigator.clipboard.writeText(`${location.origin}/join?code=${team.invite_code}`);
                    setCopied(team.id + 1000);
                    setTimeout(() => setCopied(null), 2000);
                  }}
                >
                  <Icon name={copied === team.id + 1000 ? 'check' : 'swap'} size={13} />
                  {t(copied === team.id + 1000 ? 'Copied' : 'Copy the invite link')}
                </button>
                <button
                  type="button"
                  className="btn btn-quiet btn-sm"
                  disabled={busy}
                  title={t('A new code locks the old one out')}
                  onClick={() => void run(teamApi.rotateCode(team.id))}
                >
                  <Icon name="repeat" size={13} />
                  {t('New code')}
                </button>
                {team.invite_code_expires_at && (
                  <span className="field-hint basis-full">
                    {new Date(team.invite_code_expires_at) > new Date()
                      ? `${t('Works until')} ${until(team.invite_code_expires_at, lang)}. ${t('A code lasts a week; a new one starts a new week.')}`
                      : t('This code has run out. Issue a new one to let people in.')}
                  </span>
                )}
              </div>
            )}

            {typeof team.join_approval === 'boolean' && (
              <label className="mt-3 flex items-center gap-2 text-[0.88rem]">
                <input
                  type="checkbox"
                  checked={team.join_approval}
                  disabled={busy}
                  onChange={(event) => void run(teamApi.setApproval(team.id, event.target.checked))}
                />
                {t('Let people in only once I or a manager says yes')}
              </label>
            )}

            {(requests[team.id] ?? []).length > 0 && (
              <div className="mt-3 flex flex-col gap-1.5">
                <span className="field-label">{t('Waiting to be let in')}</span>
                {requests[team.id].map((request) => (
                  <div key={request.id} className="flex flex-wrap items-center gap-2 text-[0.88rem]">
                    <span>{request.display_name}</span>
                    <span className="ml-auto flex gap-1.5">
                      <button
                        type="button"
                        className="btn btn-primary btn-sm"
                        disabled={busy}
                        onClick={() => void run(teamApi.approve(team.id, request.id))}
                      >
                        {t('Let in')}
                      </button>
                      <button
                        type="button"
                        className="btn btn-quiet btn-sm"
                        disabled={busy}
                        onClick={() => void run(teamApi.decline(team.id, request.id))}
                      >
                        {t('Turn away')}
                      </button>
                    </span>
                  </div>
                ))}
              </div>
            )}
          </section>
        ))
      )}

      {/* ==== Join ==== */}
      <section className="card reveal p-4">
        <h2 className="mb-2 text-[0.98rem] font-bold">{t('Join a crew')}</h2>
        {/* Labelled fields, each on its own line: a placeholder for a name
            vanished as soon as somebody typed, and squeezed beside the code it
            was cut down to «Name for» on a phone. */}
        <div className="flex flex-col items-start gap-2">
          <label className="w-40">
            <span className="field-label">{t('Invite code')}</span>
            <input
              className="field-input uppercase tracking-[0.15em]"
              maxLength={6}
              placeholder="ABC123"
              value={joinCode}
              onChange={(event) => setJoinCode(event.target.value.toUpperCase())}
            />
          </label>
          <label className="w-full">
            <span className="field-label">{t('Name the crew sees (optional)')}</span>
            <input
              className="field-input"
              maxLength={40}
              value={displayName}
              onChange={(event) => setDisplayName(event.target.value)}
            />
          </label>
          <button
            type="button"
            className="btn btn-primary"
            disabled={busy || joinCode.trim() === ''}
            onClick={() =>
              void run(
                teamApi.join(joinCode.trim(), displayName.trim() || null).then((joined) => {
                  setNotice(
                    t(
                      joined.pending
                        ? 'Request sent. You will see the rota once the owner or a manager lets you in.'
                        : 'You are in. If this team is one of your places, pick it under «You, on this rota»: the crew then sees only that place’s shifts.',
                    ),
                  );
                }),
                () => {
                  setJoinCode('');
                  setDisplayName('');
                },
              )
            }
          >
            {t('Join')}
          </button>
        </div>
        <p className="field-hint mt-1.5">{t('Ask whoever runs the rota for the six-letter code.')}</p>
      </section>

      {/* ==== The second factor, offered where it becomes relevant ==== A team owner sees the hours and — where a colle */}
      {twoFactor === false && teams.some((team) => team.is_owner) && (
        <Alert kind="info">
          <span className="flex flex-wrap items-center gap-2">
            {t('You run a rota. What colleagues who share their rate earn opens only behind two-factor.')}
            <Link className="btn btn-sm" href="/account">
              {t('Turn it on')}
            </Link>
          </span>
        </Alert>
      )}

      {/* ==== Create ==== */}
      <section className="card reveal p-4">
        <h2 className="mb-2 text-[0.98rem] font-bold">{t('Start a team')}</h2>
        <div className="flex gap-2">
          <input
            className="field-input flex-1"
            aria-label={t('Team name')}
            placeholder={t('Bar on the corner')}
            maxLength={40}
            value={newName}
            onChange={(event) => setNewName(event.target.value)}
          />
          <button
            type="button"
            className="btn btn-primary"
            disabled={busy || newName.trim() === ''}
            onClick={() => void run(teamApi.create(newName.trim()), () => setNewName(''))}
          >
            {t('Create')}
          </button>
        </div>
        <p className="field-hint mt-1.5">
          {t('A shared rota shows who is on and for how long. Rates, tips and sales stay yours.')}
        </p>
      </section>
    </div>
  );
}
