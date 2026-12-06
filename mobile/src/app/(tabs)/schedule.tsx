import { Ionicons } from '@expo/vector-icons';
import { useFocusEffect, useLocalSearchParams, useRouter } from 'expo-router';
import { useCallback, useEffect, useMemo, useState } from 'react';
import {
  Alert,
  Modal,
  Pressable,
  RefreshControl,
  ScrollView,
  StyleSheet,
  Switch,
  Text,
  TextInput,
  useColorScheme,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Loading, Press } from '@/components/motion';
import { Colors, Palette } from '@/constants/theme';
import { api, ApiError } from '@/lib/api';
import { dayLabel, pad, todayKey } from '@/lib/calendar';
import { inviteCode } from '@/lib/invite-link';
import { answerable } from '@/lib/swaps';
import { hoursOn, plural, rateLine, ShiftTemplate } from '@/lib/types';
import { t } from '@/lib/i18n';

interface Team {
  id: number;
  name: string;
  is_owner: boolean;
  member_count: number;
  invite_code: string | null;
  /** How many wait at the door, for the owner and the managers; null or absent for everybody else. */
  join_requests?: number | null;
  /** True on joining a team that lets people in by hand: asked, not yet in. */
  pending?: boolean;
}

/** Somebody waiting to be let into the team. */
interface JoinRequest {
  id: number;
  display_name: string;
  requested_at: string;
}

/** A team you asked to join and are waiting on. */
interface Waiting {
  team_id: number;
  team_name: string;
}

interface Assignment {
  id: number;
  user_id: number;
  user_name: string;
  date: string;
  title: string;
  start: string;
  end: string;
  note: string | null;
  status: 'draft' | 'published' | 'accepted' | 'declined';
}

interface Blocked {
  user_id: number;
  date: string;
  reason: string | null;
  mine: boolean;
}

interface Board {
  members: { user_id: number; display_name: string; is_manager: boolean }[];
  assignments: Assignment[];
  can_plan: boolean;
  can_grant: boolean;
  blocked: Blocked[];
}

interface RotaMember {
  member_id: number;
  display_name: string;
  is_you: boolean;
  colour: string;
  /** Only on your own row. */
  private_by_default?: boolean | null;
  /** Only on your own row; absent from a server older than the switch. */
  share_gigs?: boolean | null;
}

interface RotaEntry {
  day_shift_id: number;
  member_id: number;
  date: string;
  shift_name: string;
  member_colour: string;
  start_time: string;
  end_time: string;
  needs_cover: boolean;
  is_mine: boolean;
}

/** A crew member busy elsewhere that day — the hours, not the money and not what kind of work it is. */
interface RotaGig {
  member_id: number;
  date: string;
  start: string;
  end: string;
  /** Your own outing, which the crew is not shown. */
  only_you?: boolean;
}

/** A swap in flight: two shifts and two agreements. */
/** One request for time off. */
interface Leave {
  id: number;
  user_id: number;
  user_name: string;
  from: string;
  to: string;
  days: number;
  reason: string | null;
  /** Revoked and withdrawn are approvals taken back, kept on the list rather than gone. */
  status: 'pending' | 'approved' | 'declined' | 'revoked' | 'withdrawn';
  decided_by: string | null;
  decided_on: string | null;
  decision_note: string | null;
  mine: boolean;
  can_decide: boolean;
}

interface Swap {
  id: number;
  mine: boolean;
  proposer_name: string;
  target_name: string;
  proposer_date: string;
  proposer_shift: string;
  proposer_start: string;
  proposer_end: string;
  target_date: string;
  target_shift: string;
  target_start: string;
  target_end: string;
  note: string | null;
  status: 'pending' | 'accepted' | 'declined' | 'cancelled';
  created_at: string;
}

interface Rota {
  team_name: string;
  members: RotaMember[];
  entries: RotaEntry[];
  gig_outings: RotaGig[];
}

/** Fourteen days: the horizon a crew actually argues about. */
const HORIZON = 14;

const windowDates = (): string[] => {
  const today = new Date(`${todayKey()}T00:00:00`);

  return Array.from({ length: HORIZON }, (_, step) => {
    const at = new Date(today);

    at.setDate(at.getDate() + step);

    // Local parts, not toISOString: east of Greenwich that reads a local
    // midnight as the previous day, and the fortnight starts yesterday.
    return `${at.getFullYear()}-${pad(at.getMonth() + 1)}-${pad(at.getDate())}`;
  });
};

/** The crew's fortnight, from the crew's side. */
export default function ScheduleScreen() {
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const insets = useSafeAreaInsets();
  const router = useRouter();

  const dates = useMemo(windowDates, []);
  const span = { from: dates[0], to: dates[dates.length - 1] };

  const [teams, setTeams] = useState<Team[] | null>(null);
  const [teamId, setTeamId] = useState<number | null>(null);
  const [board, setBoard] = useState<Board | null>(null);
  const [rota, setRota] = useState<Rota | null>(null);
  const [swaps, setSwaps] = useState<Swap[]>([]);
  const [leave, setLeave] = useState<Leave[]>([]);
  const [mine, setMine] = useState<Assignment[]>([]);
  const [templates, setTemplates] = useState<ShiftTemplate[]>([]);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [joining, setJoining] = useState(false);
  const [invited, setInvited] = useState<string | null>(null);
  const [accepting, setAccepting] = useState<Assignment | null>(null);
  const [requests, setRequests] = useState<JoinRequest[]>([]);
  const [waiting, setWaiting] = useState<Waiting[]>([]);

  const loadTeams = useCallback(async () => {
    try {
      const list = await api<Team[]>('/shifter/v1/teams');

      setTeams(list);
      // A team left or deleted on the team screen is not one to keep asking for.
      setTeamId((current) =>
        current !== null && list.some((team) => team.id === current) ? current : (list[0]?.id ?? null),
      );
    } catch {
      setTeams([]);
      setError(t('Не дотянулись до сервера.'));
    }

    // A server from before the door existed has no such list, which is
    // nobody waiting rather than something to complain about.
    setWaiting(await api<Waiting[]>('/shifter/v1/teams/waiting').catch(() => []));
  }, []);

  // An invite link opened in the app lands here with its code: the door to
  // the team opens with the code already in it, and the address forgets it,
  // so coming back to the tab does not open it again.
  const { join: linked } = useLocalSearchParams<{ join?: string }>();

  useEffect(() => {
    const code = inviteCode(linked);

    if (code === null) return;

    setInvited(code);
    setJoining(true);
    router.setParams({ join: undefined });
  }, [linked, router]);

  // Focus, not mount: the team screen opens over this one, and coming back
  // from leaving, deleting or renaming a team must not keep the old one.
  useFocusEffect(
    useCallback(() => {
      void loadTeams();
    }, [loadTeams]),
  );

  // Who is at the door, for whoever can let them in.
  const letsIn = (teams ?? []).find((team) => team.id === teamId)?.join_requests;

  useEffect(() => {
    if (teamId === null || letsIn === null || letsIn === undefined || letsIn === 0) {
      setRequests([]);

      return;
    }

    void api<JoinRequest[]>(`/shifter/v1/teams/${teamId}/requests`)
      .then(setRequests)
      .catch(() => setRequests([]));
  }, [teamId, letsIn]);

  /** Letting somebody in, or turning them away. */
  const answerDoor = async (request: JoinRequest, letIn: boolean) => {
    if (teamId === null) return;

    try {
      setRequests(
        await api<JoinRequest[]>(
          `/shifter/v1/teams/${teamId}/requests/${request.id}${letIn ? '/approve' : ''}`,
          letIn ? { method: 'POST', body: {} } : { method: 'DELETE' },
        ),
      );
      await loadTeams();
      await load();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не сохранилось.'));
    }
  };

  /** Your own say over what this crew sees of you. */
  const saveMembership = async (changes: { private_by_default?: boolean; share_gigs?: boolean }) => {
    if (teamId === null) return;

    try {
      await api(`/shifter/v1/teams/${teamId}/me`, { method: 'PATCH', body: changes });
      await load();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не сохранилось.'));
    }
  };

  const withdraw = async (row: Waiting) => {
    try {
      await api(`/shifter/v1/teams/${row.team_id}/me`, { method: 'DELETE' });
      await loadTeams();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не получилось.'));
    }
  };

  const load = useCallback(async () => {
    if (teamId === null) return;

    try {
      const [boardData, rotaData, mineData, shifts, swapRows, leaveRows] = await Promise.all([
        api<Board>(`/shifter/v1/teams/${teamId}/planner?from=${span.from}&to=${span.to}`),
        api<Rota>(`/shifter/v1/teams/${teamId}/rota?from=${span.from}&to=${span.to}`),
        api<Assignment[]>(`/shifter/v1/teams/${teamId}/planner/mine`),
        api<ShiftTemplate[]>('/shifter/v1/shifts'),
        api<Swap[]>(`/shifter/v1/teams/${teamId}/swaps`),
        api<Leave[]>(`/shifter/v1/teams/${teamId}/planner/leave`),
      ]);

      setBoard(boardData);
      setRota(rotaData);
      setSwaps(swapRows);
      setLeave(leaveRows);
      setMine(mineData);
      setTemplates(shifts.filter((item) => !item.archived));
      setError(null);
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не дотянулись до сервера.'));
    }
  }, [teamId, span.from, span.to]);

  // On focus as well: a place bound on the team screen changes what the rota holds.
  useFocusEffect(
    useCallback(() => {
      void load();
    }, [load]),
  );

  const decide = async (assignment: Assignment, templateId: number | null) => {
    if (teamId === null) return;

    try {
      await api(
        `/shifter/v1/teams/${teamId}/planner/assignments/${assignment.id}/${templateId === null ? 'decline' : 'accept'}`,
        { method: 'POST', body: templateId === null ? {} : { template_id: templateId } },
      );
      setAccepting(null);
      await load();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не отправилось.'));
    }
  };

  const decideSwap = async (swap: Swap, take: boolean) => {
    if (teamId === null) return;

    try {
      await api(
        `/shifter/v1/teams/${teamId}/swaps/${swap.id}/${take ? 'accept' : 'withdraw'}`,
        { method: 'POST', body: {} },
      );
      await load();
    } catch (caught) {
      const said = caught instanceof ApiError ? caught.message : t('Не получилось.');

      // A refusal usually means the offer is over — a shift was worked, or
      // somebody answered first — so the list is read again and the row that
      // can no longer be answered leaves it. The reason goes up after the
      // read, because a read that goes through clears the line.
      await load();
      setError(said);
    }
  };

  const blockDay = async (date: string) => {
    if (teamId === null) return;

    try {
      await api(`/shifter/v1/teams/${teamId}/planner/availability`, {
        method: 'POST',
        body: { date, reason: null },
      });
      await load();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не сохранилось.'));
    }
  };

  /** Answering somebody's holiday, or taking your own back. */
  const decideLeave = async (id: number, approve: boolean | null) => {
    if (teamId === null) return;

    try {
      setLeave(
        approve === null
          ? await api<Leave[]>(`/shifter/v1/teams/${teamId}/planner/leave/${id}`, {
              method: 'DELETE',
            })
          : await api<Leave[]>(`/shifter/v1/teams/${teamId}/planner/leave/${id}/decision`, {
              method: 'POST',
              body: { approve, note: null },
            }),
      );
      await load();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не сохранилось.'));
    }
  };

  const offered = mine.filter((row) => row.status === 'published');
  const openSwaps = answerable(swaps, todayKey());
  const blockedDays = new Set((board?.blocked ?? []).filter((row) => row.mine).map((row) => row.date));

  const names = new Map((rota?.members ?? []).map((member) => [member.member_id, member]));
  const you = rota?.members.find((member) => member.is_you) ?? null;
  const shiftsByDate = new Map<string, RotaEntry[]>();
  const gigsByDate = new Map<string, RotaGig[]>();

  for (const entry of rota?.entries ?? [])
    shiftsByDate.set(entry.date, [...(shiftsByDate.get(entry.date) ?? []), entry]);

  for (const outing of rota?.gig_outings ?? [])
    gigsByDate.set(outing.date, [...(gigsByDate.get(outing.date) ?? []), outing]);

  const rosterEntry = (
    <Press style={styles.rosterEntry} onPress={() => router.push('/roster')}>
      <Ionicons name="calendar-outline" size={20} color={palette.accent} />
      <View style={styles.grow}>
        <Text style={styles.rosterEntryTitle}>{t('График по ссылке')}</Text>
        <Text style={styles.rosterEntryHint}>
          {t('Вы пишете месяц за всех и кидаете одну ссылку в чат. Аккаунты никому не нужны, в личные календари ничего не попадает.')}
        </Text>
      </View>
      <Ionicons name="chevron-forward" size={18} color={palette.textSecondary} />
    </Press>
  );

  return (
    <>
      <ScrollView
        style={styles.screen}
        contentContainerStyle={[styles.content, { paddingTop: insets.top + 10 }]}
        refreshControl={
          <RefreshControl
            refreshing={refreshing}
            onRefresh={() => {
              setRefreshing(true);
              // The teams as well as the rota: being let in, or somebody new
              // at the door, happens while the tab is open.
              void Promise.all([loadTeams(), load()]).finally(() => setRefreshing(false));
            }}
          />
        }
      >
        <View style={styles.titleRow}>
          <Text style={styles.title}>{t('График')}</Text>
          {teamId !== null && (
            <Press
              style={styles.boardButton}
              onPress={() => router.push(`/crew?teamId=${teamId}`)}
            >
              <Ionicons name="cash-outline" size={15} color={palette.accent} />
              <Text style={styles.boardButtonText}>{t('Смена')}</Text>
            </Press>
          )}
          {teamId !== null && (
            <Press
              style={styles.boardButton}
              onPress={() => router.push(`/team?teamId=${teamId}`)}
            >
              <Ionicons name="people-outline" size={15} color={palette.accent} />
              <Text style={styles.boardButtonText}>{t('Команда')}</Text>
            </Press>
          )}
          {board?.can_plan === true && (
            <Press style={styles.boardButton} onPress={() => router.push('/board')}>
              <Ionicons name="grid-outline" size={15} color={palette.accent} />
              <Text style={styles.boardButtonText}>{t('Доска')}</Text>
            </Press>
          )}
        </View>

        {/* The schedule by link, named apart from the team and saying who it
            is for. First on the tab without a team; under the team's own
            schedule with one, so it does not read as the way to share it. */}
        {(teams === null || teams.length === 0) && rosterEntry}

        {teams === null && <Loading colour={palette.backgroundElement} rows={2} height={150} />}

        {waiting.map((row) => (
          <View key={`waiting-${row.team_id}`} style={styles.offerBox}>
            <View style={styles.offerRow}>
              <Text style={[styles.offerWhat, styles.grow]}>
                {t('Ждёте одобрения в')} «{row.team_name}»
              </Text>
              <Press style={styles.no} onPress={() => void withdraw(row)}>
                <Text style={styles.noText}>{t('Отозвать')}</Text>
              </Press>
            </View>
          </View>
        ))}

        {teams !== null && teams.length === 0 && (
          <View style={styles.card}>
            <Text style={styles.cardTitle}>{t('Вы пока не в команде')}</Text>
            <Text style={styles.lead}>{t('Попросите у старшего код приглашения — и увидите общий график, свои смены и кто выходит вместе с вами.')}</Text>
            <Text style={styles.hint}>
              {t('Команда — для тех, у кого у каждого свой аккаунт Shifter: смены попадают в личный календарь каждого, работают подмены и обмены.')}
            </Text>
            <Press style={styles.primary} onPress={() => setJoining(true)}>
              <Text style={styles.primaryText}>{t('Ввести код')}</Text>
            </Press>
          </View>
        )}

        {teams !== null && teams.length > 1 && (
          <ScrollView horizontal showsHorizontalScrollIndicator={false} contentContainerStyle={styles.teamRow}>
            {teams.map((team) => (
              <Press
                selected={team.id === teamId}
                key={team.id}
                style={[styles.teamChip, team.id === teamId && styles.teamChipOn]}
                onPress={() => setTeamId(team.id)}
              >
                <Text style={[styles.teamChipText, team.id === teamId && styles.teamChipTextOn]}>
                  {team.name}
                </Text>
              </Press>
            ))}
          </ScrollView>
        )}

        {error !== null && <Text style={styles.error}>{error}</Text>}

        {offered.length > 0 && (
          <View style={styles.offerBox}>
            <Text style={styles.offerTitle}>{t('Вам предложили смены')}</Text>
            {offered.map((row) => (
              <View key={row.id} style={styles.offerRow}>
                <View style={styles.grow}>
                  <Text style={styles.offerWhen}>{dayLabel(row.date)}</Text>
                  <Text style={styles.offerWhat}>
                    {row.title} · {row.start}–{row.end}
                  </Text>
                </View>
                <Press style={styles.yes} onPress={() => setAccepting(row)}>
                  <Text style={styles.yesText}>{t('Беру')}</Text>
                </Press>
                <Press style={styles.no} onPress={() => void decide(row, null)}>
                  <Text style={styles.noText}>{t('Не могу')}</Text>
                </Press>
              </View>
            ))}
          </View>
        )}

        {/* Time off. Waiting requests only: an answered holiday is history,
            and history belongs on the web where there is room for it. */}
        {leave.filter((row) => row.status === 'pending').length > 0 && (
          <View style={styles.offerBox}>
            <Text style={styles.offerTitle}>{t('Просят выходные')}</Text>
            {leave
              .filter((row) => row.status === 'pending')
              .map((row) => (
                <View key={row.id} style={styles.offerRow}>
                  <View style={styles.grow}>
                    <Text style={styles.offerWhen}>
                      {row.mine ? t('Вы') : row.user_name} · {plural(row.days, t('день'), t('дня'), t('дней'))}
                    </Text>
                    <Text style={styles.offerWhat}>
                      {row.from === row.to ? dayLabel(row.from) : `${dayLabel(row.from)} — ${dayLabel(row.to)}`}
                      {row.reason !== null ? ` · ${row.reason}` : ''}
                    </Text>
                  </View>
                  {row.can_decide && (
                    <>
                      <Press style={styles.yes} onPress={() => void decideLeave(row.id, true)}>
                        <Text style={styles.yesText}>{t('Можно')}</Text>
                      </Press>
                      <Press style={styles.no} onPress={() => void decideLeave(row.id, false)}>
                        <Text style={styles.noText}>{t('Нет')}</Text>
                      </Press>
                    </>
                  )}
                  {row.mine && (
                    <Press style={styles.no} onPress={() => void decideLeave(row.id, null)}>
                      <Text style={styles.noText}>{t('Отозвать')}</Text>
                    </Press>
                  )}
                </View>
              ))}
          </View>
        )}

        {requests.length > 0 && (
          <View style={styles.offerBox}>
            <Text style={styles.offerTitle}>{t('Просятся в команду')}</Text>
            {requests.map((row) => (
              <View key={row.id} style={styles.offerRow}>
                <Text style={[styles.offerWhen, styles.grow]}>{row.display_name}</Text>
                <Press style={styles.yes} onPress={() => void answerDoor(row, true)}>
                  <Text style={styles.yesText}>{t('Впустить')}</Text>
                </Press>
                <Press style={styles.no} onPress={() => void answerDoor(row, false)}>
                  <Text style={styles.noText}>{t('Отказать')}</Text>
                </Press>
              </View>
            ))}
          </View>
        )}

        {openSwaps.length > 0 && (
          <View style={styles.swapBox}>
            <Text style={styles.offerTitle}>{t('Обмены сменами')}</Text>
            {openSwaps.map((swap) => (
              <View key={swap.id} style={styles.swapRow}>
                <Text style={styles.swapWho}>
                  {swap.mine
                    ? `${t('Вы предложили')} ${swap.target_name}`
                    : `${swap.proposer_name} ${t('предлагает обмен')}`}
                </Text>
                <Text style={styles.swapWhat}>
                  {dayLabel(swap.proposer_date)} · {swap.proposer_shift} {swap.proposer_start}–
                  {swap.proposer_end}
                </Text>
                <Text style={styles.swapArrow}>⇅</Text>
                <Text style={styles.swapWhat}>
                  {dayLabel(swap.target_date)} · {swap.target_shift} {swap.target_start}–
                  {swap.target_end}
                </Text>
                {swap.note !== null && swap.note !== '' && (
                  <Text style={styles.swapNote}>«{swap.note}»</Text>
                )}

                {/* Only the other side can agree; the proposer can only take
                    it back, which is why these are not the same button. */}
                <Press
                  style={[swap.mine ? styles.no : styles.yes, styles.swapButton]}
                  onPress={() => void decideSwap(swap, !swap.mine)}
                >
                  <Text style={swap.mine ? styles.noText : styles.yesText}>
                    {swap.mine ? t('Отозвать') : t('Согласиться')}
                  </Text>
                </Press>
              </View>
            ))}
          </View>
        )}

        {teamId !== null && board !== null && (
          <>
            <Text style={styles.sectionTitle}>{t('Кто выходит')}</Text>

            {dates.map((date) => {
              const rows = shiftsByDate.get(date) ?? [];
              const outings = gigsByDate.get(date) ?? [];
              const blocked = blockedDays.has(date);

              return (
                <View key={date} style={styles.dayCard}>
                  <View style={styles.dayHead}>
                    <Text style={[styles.dayName, date === todayKey() && styles.dayNameToday]}>
                      {dayLabel(date)}
                    </Text>
                    <Press hitSlop={8} onPress={() => void blockDay(date)}>
                      <Text style={[styles.block, blocked && styles.blockOn]}>
                        {blocked ? t('не могу ✓') : t('не могу')}
                      </Text>
                    </Press>
                  </View>

                  {rows.length === 0 && outings.length === 0 ? (
                    <Text style={styles.dayEmpty}>{t('никого не поставили')}</Text>
                  ) : (
                    <>
                      {rows.map((entry) => (
                        <View key={entry.day_shift_id} style={styles.personRow}>
                          <View style={[styles.dot, { backgroundColor: entry.member_colour }]} />
                          <Text style={styles.personName} numberOfLines={1}>
                            {names.get(entry.member_id)?.display_name ?? t('кто-то')}
                            {entry.is_mine ? t(' · вы') : ''}
                          </Text>
                          {entry.needs_cover && <Text style={styles.cover}>{t('ищет замену')}</Text>}
                          <Text style={styles.personWhen}>
                            {entry.start_time}–{entry.end_time}
                          </Text>
                        </View>
                      ))}

                      {/* A crew member going out on the board is not absent — they are working somewhere else, and the crew planning… */}
                      {outings.map((outing, at) => (
                        <View
                          key={`gig-${outing.member_id}-${at}`}
                          style={[styles.personRow, outing.only_you === true && styles.onlyYou]}
                        >
                          <View style={[styles.dot, { backgroundColor: palette.textSecondary }]} />
                          <Text style={styles.personName} numberOfLines={1}>
                            {names.get(outing.member_id)?.display_name ?? t('кто-то')}
                          </Text>
                          <Text style={styles.outing}>
                            {outing.only_you === true ? t('видно только вам') : t('подработка')}
                          </Text>
                          <Text style={styles.personWhen}>
                            {outing.start}–{outing.end}
                          </Text>
                        </View>
                      ))}
                    </>
                  )}
                </View>
              );
            })}

            {you !== null && (
              <View style={styles.card}>
                <Text style={styles.cardTitle}>{t('Что видит команда')}</Text>
                <View style={styles.switchRow}>
                  <Text style={[styles.lead, styles.grow]}>{t('Скрывать мои смены, пока я их не покажу')}</Text>
                  <Switch
                    value={you.private_by_default === true}
                    onValueChange={(value) => void saveMembership({ private_by_default: value })}
                  />
                </View>
                <View style={styles.switchRow}>
                  <Text style={[styles.lead, styles.grow]}>{t('Показывать мои подработки команде')}</Text>
                  <Switch
                    value={you.share_gigs === true}
                    onValueChange={(value) => void saveMembership({ share_gigs: value })}
                  />
                </View>
                <Text style={styles.hint}>
                  {t('Только день и часы, и только подработки, на которые вы сами согласились. Выключено — их здесь видите только вы.')}
                </Text>
              </View>
            )}
          </>
        )}

        {teams !== null && teams.length > 0 && rosterEntry}
      </ScrollView>

      <JoinModal
        open={joining}
        code={invited}
        palette={palette}
        onClose={() => {
          setJoining(false);
          // A link's code is for that one door: typed by hand next time.
          setInvited(null);
        }}
        onJoined={async (team) => {
          setJoining(false);
          setInvited(null);

          // Asked, not in: the team opens once somebody lets them in, and
          // until then it is a request they are waiting on.
          if (team.pending === true) {
            await loadTeams();

            return;
          }

          setTeams((list) => [...(list ?? []), team]);
          setTeamId(team.id);

          // Said once, at the door: a team with no place set sees every
          // shift of yours, the second job's included.
          Alert.alert(
            t('Вы в команде'),
            t('Команда видит ваши смены со всех мест. Если работаете не только здесь, выберите место этой команды.'),
            [
              { text: t('Позже'), style: 'cancel' },
              { text: t('Выбрать место'), onPress: () => router.push(`/team?teamId=${team.id}`) },
            ],
          );
        }}
      />

      <TemplateModal
        assignment={accepting}
        templates={templates}
        palette={palette}
        onClose={() => setAccepting(null)}
        onPick={(templateId) => {
          if (accepting !== null) void decide(accepting, templateId);
        }}
        onMade={() => void load()}
      />
    </>
  );
}

/** Accepting a shift means it lands on your own calendar, and a shift on your calendar has to be priced. */
function TemplateModal({
  assignment,
  templates,
  palette,
  onClose,
  onPick,
  onMade,
}: {
  assignment: Assignment | null;
  templates: ShiftTemplate[];
  palette: Palette;
  onClose: () => void;
  onPick: (templateId: number) => void;
  onMade: () => void;
}) {
  const styles = makeStyles(palette);

  const [making, setMaking] = useState(false);
  const [period, setPeriod] = useState<'hour' | 'day' | 'month'>('hour');
  const [amount, setAmount] = useState('');
  const [percent, setPercent] = useState('');
  const [pooled, setPooled] = useState(false);
  const [poolShare, setPoolShare] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  /** What a template would run on the day this shift falls on. */
  const hoursFor = (template: ShiftTemplate) =>
    assignment === null ? template : hoursOn(template, assignment.date);

  useEffect(() => {
    setMaking(templates.length === 0);
    setAmount('');
    setPercent('');
    setPooled(false);
    setPoolShare('');
    setFailed(null);
  }, [assignment, templates.length]);

  const create = async () => {
    if (assignment === null) return;

    setBusy(true);
    setFailed(null);

    try {
      // The hours come from the shift being offered — they are the one part
      // nobody should have to retype.
      const made = await api<ShiftTemplate>('/shifter/v1/shifts', {
        method: 'POST',
        body: {
          name: assignment.title,
          symbol: null,
          location_id: null,
          start_time: assignment.start,
          end_time: assignment.end,
          salary_period: period,
          salary_amount: Number(amount.replace(',', '.')) || 0,
          break_minutes: 0,
          colour: null,
          revenue_percent: percent.trim() === '' ? null : Number(percent.replace(',', '.')),
          tip_source: pooled ? 'pool' : 'personal',
          tip_pool_percent: pooled && poolShare.trim() !== '' ? Number(poolShare.replace(',', '.')) : null,
        },
      });

      onMade();
      onPick(made.id);
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Шаблон не создался.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal visible={assignment !== null} animationType="slide" transparent onRequestClose={onClose}>
      {/* A full-screen «tap outside to close». */}
      <Pressable
        style={styles.backdrop}
        accessibilityRole="button"
        accessibilityLabel={t('Закрыть')}
        onPress={onClose}
      />
      <ScrollView style={styles.tallSheet} contentContainerStyle={styles.tallSheetInner}>
        <Text style={styles.sheetTitle}>{t('Чем считать эту смену')}</Text>
        <Text style={styles.lead}>
          {assignment !== null
            ? `${assignment.title} · ${dayLabel(assignment.date)}, ${assignment.start}–${assignment.end}`
            : ''}
        </Text>

        {!making && (
          <>
            {templates.map((template) => (
              <Press key={template.id} style={styles.templateRow} onPress={() => onPick(template.id)}>
                <View style={styles.grow}>
                  <Text style={styles.templateName}>{template.name}</Text>
                  <Text style={styles.templateTime}>
                    {hoursFor(template).start_time}–{hoursFor(template).end_time} · {rateLine(template)}
                  </Text>
                </View>
              </Press>
            ))}

            <Press style={styles.ghostRow} onPress={() => setMaking(true)}>
              <Ionicons name="add-circle-outline" size={20} color={palette.accent} />
              <Text style={styles.ghostRowText}>{t('Новый шаблон по этой смене')}</Text>
            </Press>
          </>
        )}

        {making && (
          <>
            <Text style={styles.fieldLabel}>{t('Платят')}</Text>
            <View style={styles.segmentRow}>
              {([
                ['hour', t('за час')],
                ['day', t('за смену')],
                ['month', t('в месяц')],
              ] as const).map(([value, label]) => (
                <Press
                  selected={period === value}
                  key={value}
                  style={[styles.segment, period === value && styles.segmentOn]}
                  onPress={() => setPeriod(value)}
                >
                  <Text style={[styles.segmentText, period === value && styles.segmentTextOn]}>
                    {label}
                  </Text>
                </Press>
              ))}
            </View>

            <TextInput
              style={styles.input}
              value={amount}
              onChangeText={setAmount}
              keyboardType="numeric"
              placeholder={t("Сумма, ₴")}
              placeholderTextColor={palette.textSecondary}
            />

            <Text style={styles.fieldLabel}>{t('Плюс процент от выручки')}</Text>
            <TextInput
              style={styles.input}
              value={percent}
              onChangeText={setPercent}
              keyboardType="numeric"
              placeholder={t("без процента")}
              placeholderTextColor={palette.textSecondary}
            />
            <Text style={styles.hint}>{t('Ставку и процент можно взять вместе — тогда каждый день будет спрашивать выручку смены.')}</Text>

            <Text style={styles.fieldLabel}>{t('Чаевые')}</Text>
            <View style={styles.segmentRow}>
              {([
                [false, t('свои')],
                [true, t('доля общака')],
              ] as const).map(([value, label]) => (
                <Press
                  selected={pooled === value}
                  key={label}
                  style={[styles.segment, pooled === value && styles.segmentOn]}
                  onPress={() => setPooled(value)}
                >
                  <Text style={[styles.segmentText, pooled === value && styles.segmentTextOn]}>
                    {label}
                  </Text>
                </Press>
              ))}
            </View>

            {pooled && (
              <>
                <TextInput
                  style={styles.input}
                  value={poolShare}
                  onChangeText={setPoolShare}
                  keyboardType="numeric"
                  placeholder={t("Ваша доля, %")}
                  placeholderTextColor={palette.textSecondary}
                />
                <Text style={styles.hint}>{t('Каждый день вводите общак — вашу долю посчитаем сами.')}</Text>
              </>
            )}

            {failed !== null && <Text style={styles.error}>{failed}</Text>}

            <Press
              style={[styles.primary, busy && { opacity: 0.6 }]}
              disabled={busy}
              onPress={() => void create()}
            >
              <Text style={styles.primaryText}>
                {busy ? t('Создаём…') : t('Создать и взять смену')}
              </Text>
            </Press>

            {templates.length > 0 && (
              <Press style={styles.ghostRow} onPress={() => setMaking(false)}>
                <Text style={styles.ghostRowText}>{t('Выбрать из готовых')}</Text>
              </Press>
            )}
          </>
        )}
      </ScrollView>
    </Modal>
  );
}

function JoinModal({
  open,
  code: linked,
  palette,
  onClose,
  onJoined,
}: {
  open: boolean;
  /** The code an invite link brought, put in the field for the person to confirm. */
  code: string | null;
  palette: Palette;
  onClose: () => void;
  onJoined: (team: Team) => void;
}) {
  const styles = makeStyles(palette);
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  useEffect(() => {
    if (open && linked !== null) {
      setCode(linked);
      setFailed(null);
    }
  }, [open, linked]);

  const join = async () => {
    setBusy(true);
    setFailed(null);

    try {
      onJoined(
        await api<Team>('/shifter/v1/teams/join', {
          method: 'POST',
          body: { invite_code: code.trim(), display_name: null },
        }),
      );
      setCode('');
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Код не подошёл.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal visible={open} animationType="slide" transparent onRequestClose={onClose}>
      {/* A full-screen «tap outside to close». */}
      <Pressable
        style={styles.backdrop}
        accessibilityRole="button"
        accessibilityLabel={t('Закрыть')}
        onPress={onClose}
      />
      <View style={styles.sheet}>
        <Text style={styles.sheetTitle}>{t('Код приглашения')}</Text>
        <TextInput
          style={styles.input}
          value={code}
          onChangeText={setCode}
          autoCapitalize="characters"
          placeholder="ABCD-1234"
          placeholderTextColor={palette.textSecondary}
        />
        {failed !== null && <Text style={styles.error}>{failed}</Text>}
        <Press
          style={[styles.primary, (busy || code.trim() === '') && { opacity: 0.5 }]}
          disabled={busy || code.trim() === ''}
          onPress={() => void join()}
        >
          <Text style={styles.primaryText}>{busy ? t('Заходим…') : t('Войти в команду')}</Text>
        </Press>
      </View>
    </Modal>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    content: { padding: 14, paddingBottom: 48, gap: 10 },
    titleRow: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
    title: { color: palette.text, fontSize: 30, fontWeight: '800' },
    boardButton: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 6,
      borderColor: palette.accent,
      borderWidth: 1,
      backgroundColor: palette.accentSoft,
      borderRadius: 999,
      paddingHorizontal: 13,
      paddingVertical: 7,
    },
    boardButtonText: { color: palette.accent, fontSize: 13, fontWeight: '700' },
    rosterEntry: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 12,
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 18,
      padding: 14,
    },
    rosterEntryTitle: { color: palette.text, fontSize: 15, fontWeight: '700' },
    rosterEntryHint: { color: palette.textSecondary, fontSize: 12.5, lineHeight: 17, marginTop: 2 },
    grow: { flex: 1 },
    error: { color: palette.danger, fontSize: 13 },
    lead: { color: palette.textSecondary, fontSize: 14, lineHeight: 20 },

    card: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 18,
      padding: 16,
      gap: 8,
    },
    cardTitle: { color: palette.text, fontSize: 17, fontWeight: '700' },

    teamRow: { gap: 8, paddingVertical: 2 },
    teamChip: {
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 14,
      paddingVertical: 8,
    },
    teamChipOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    teamChipText: { color: palette.text, fontSize: 13, fontWeight: '600' },
    teamChipTextOn: { color: '#fff' },

    offerBox: {
      backgroundColor: palette.accentSoft,
      borderColor: palette.accent,
      borderWidth: 1,
      borderRadius: 18,
      padding: 14,
      gap: 10,
    },
    offerTitle: { color: palette.text, fontSize: 16, fontWeight: '700' },
    offerRow: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    offerWhen: { color: palette.text, fontSize: 14, fontWeight: '700' },
    offerWhat: { color: palette.textSecondary, fontSize: 12, marginTop: 2 },
    yes: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingHorizontal: 14,
      paddingVertical: 8,
    },
    yesText: { color: '#fff', fontSize: 13, fontWeight: '700' },
    no: { borderColor: palette.border, borderWidth: 1, borderRadius: 999, paddingHorizontal: 12, paddingVertical: 8 },
    noText: { color: palette.textSecondary, fontSize: 13 },

    sectionTitle: { color: palette.text, fontSize: 17, fontWeight: '700', marginTop: 8 },
    swapBox: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 18,
      padding: 14,
      gap: 10,
    },
    swapRow: {
      borderTopColor: palette.border,
      borderTopWidth: StyleSheet.hairlineWidth,
      paddingTop: 10,
      gap: 3,
    },
    swapWho: { color: palette.text, fontSize: 14, fontWeight: '700' },
    swapWhat: { color: palette.textSecondary, fontSize: 13 },
    swapArrow: { color: palette.accent, fontSize: 13, fontWeight: '700' },
    swapNote: { color: palette.textSecondary, fontSize: 12, fontStyle: 'italic', marginTop: 2 },
    // A column parent would stretch these to the full width otherwise.
    swapButton: { alignSelf: 'flex-start', marginTop: 8 },
    dayCard: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 14,
      paddingHorizontal: 14,
      paddingVertical: 10,
      gap: 6,
    },
    dayHead: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
    dayName: { color: palette.text, fontSize: 14, fontWeight: '700' },
    dayNameToday: { color: palette.accent },
    block: { color: palette.textSecondary, fontSize: 12 },
    blockOn: { color: palette.danger, fontWeight: '700' },
    dayEmpty: { color: palette.textSecondary, fontSize: 12 },
    personRow: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    dot: { width: 8, height: 8, borderRadius: 4 },
    cover: { color: palette.danger, fontSize: 11 },
    outing: {
      color: palette.textSecondary,
      fontSize: 11,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 7,
      paddingVertical: 1,
      overflow: 'hidden',
    },
    personName: { color: palette.text, fontSize: 14, flex: 1 },
    onlyYou: { opacity: 0.55 },
    switchRow: { flexDirection: 'row', alignItems: 'center', gap: 10 },
    personWhen: { color: palette.textSecondary, fontSize: 12 },

    backdrop: {
      position: 'absolute',
      top: 0,
      left: 0,
      right: 0,
      bottom: 0,
      backgroundColor: 'rgba(0,0,0,0.35)',
    },
    sheet: {
      position: 'absolute',
      left: 0,
      right: 0,
      bottom: 0,
      backgroundColor: palette.background,
      borderTopLeftRadius: 24,
      borderTopRightRadius: 24,
      padding: 20,
      paddingBottom: 36,
      gap: 10,
    },
    sheetTitle: { color: palette.text, fontSize: 20, fontWeight: '800' },
    input: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 12,
      paddingHorizontal: 14,
      paddingVertical: 12,
      color: palette.text,
      fontSize: 16,
    },
    tallSheet: {
      position: 'absolute',
      left: 0,
      right: 0,
      bottom: 0,
      maxHeight: '86%',
      backgroundColor: palette.background,
      borderTopLeftRadius: 24,
      borderTopRightRadius: 24,
    },
    tallSheetInner: { padding: 20, paddingBottom: 40, gap: 10 },
    hint: { color: palette.textSecondary, fontSize: 12, lineHeight: 17 },
    fieldLabel: { color: palette.textSecondary, fontSize: 13, marginTop: 8 },
    segmentRow: { flexDirection: 'row', gap: 8 },
    segment: {
      flex: 1,
      alignItems: 'center',
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 9,
    },
    segmentOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    segmentText: { color: palette.text, fontSize: 13, fontWeight: '600' },
    segmentTextOn: { color: '#fff' },
    ghostRow: {
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 8,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 13,
      marginTop: 6,
    },
    ghostRowText: { color: palette.accent, fontSize: 14, fontWeight: '600' },
    templateRow: {
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'space-between',
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 12,
      paddingHorizontal: 14,
      paddingVertical: 12,
    },
    templateName: { color: palette.text, fontSize: 15, fontWeight: '600' },
    templateTime: { color: palette.textSecondary, fontSize: 13 },

    primary: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingVertical: 14,
      alignItems: 'center',
      marginTop: 6,
    },
    primaryText: { color: '#fff', fontSize: 15, fontWeight: '700' },
  });
