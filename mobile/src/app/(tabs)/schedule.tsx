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

import { DateField } from '@/components/date-field';
import { Loading, Press } from '@/components/motion';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { api, ApiError } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import { dayLabel, pad, todayKey } from '@/lib/calendar';
import { coverMove, leaveProblem, linkedTeam, swapChoices, teamMoves } from '@/lib/cover';
import { inviteCode } from '@/lib/invite-link';
import { answerable } from '@/lib/swaps';
import { hoursOn, plural, rateLine, ShiftTemplate } from '@/lib/types';
import { t, tf } from '@/lib/i18n';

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
  worked: boolean;
  /** Who offered to take the shift while it needs cover. */
  offers?: Wire.RotaOfferDto[];
  /** A pending swap already holds it. Absent from a server older than the flag. */
  in_swap?: boolean;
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

/**
 * How far ahead the rota is read, past the fortnight drawn day by day: as
 * far as the server answers for at once. A shift can be marked as needing
 * cover on any day, and the push that somebody is ready to take it opens
 * this tab, so a request months out has to be on it too, and so do the
 * shifts a swap can be made of.
 */
const COVER_HORIZON = 120;

const windowDates = (length: number = HORIZON): string[] => {
  const today = new Date(`${todayKey()}T00:00:00`);

  return Array.from({ length }, (_, step) => {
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

  const dates = useMemo(() => windowDates(), []);
  const span = { from: dates[0], to: dates[dates.length - 1] };
  const rotaTo = useMemo(() => {
    const ahead = windowDates(COVER_HORIZON);

    return ahead[ahead.length - 1];
  }, []);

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
  const [proposing, setProposing] = useState(false);
  const [askingLeave, setAskingLeave] = useState(false);
  /** The shift a cover move is on its way for: a second tap would only be refused. */
  const [covering, setCovering] = useState<number | null>(null);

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
  const { join: linked, team: named } = useLocalSearchParams<{ join?: string; team?: string }>();

  useEffect(() => {
    const code = inviteCode(linked);

    if (code === null) return;

    setInvited(code);
    setJoining(true);
    router.setParams({ join: undefined });
  }, [linked, router]);

  // A push about one team's rota opens it on that team, which need not be
  // the one picked last. Once the list says the reader is in it, the address
  // forgets it, so picking another team afterwards is not undone. A list that
  // failed to load, or one read before the reader joined, does not say they
  // are not: the team stays asked for until a list that has it arrives.
  useEffect(() => {
    if (named === undefined || teams === null) return;

    const id = linkedTeam(named, teams);

    if (id === null) return;

    setTeamId(id);
    router.setParams({ team: undefined });
  }, [named, teams, router]);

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
        api<Rota>(`/shifter/v1/teams/${teamId}/rota?from=${span.from}&to=${rotaTo}`),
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
  }, [teamId, span.from, span.to, rotaTo]);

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

  /**
   * Offering to take a colleague's shift, or taking the offer back. A
   * refusal usually means the shift moved on — handed to somebody else,
   * worked, no longer needing cover — so the rota is read again before the
   * reason goes up, as with the swaps.
   */
  const coverStep = async (dayShiftId: number, step: () => Promise<unknown>) => {
    setCovering(dayShiftId);

    try {
      await step();
      await load();
    } catch (caught) {
      const said = caught instanceof ApiError ? caught.message : t('Не получилось.');

      await load();
      setError(said);
    } finally {
      setCovering(null);
    }
  };

  /** Handing your shift to whoever offered: it leaves your calendar, and they are told it is theirs. */
  const handOver = async (dayShiftId: number, offerId: number) => {
    if (teamId === null) return;

    setCovering(dayShiftId);

    try {
      const given = await teamMoves.acceptCover(teamId, offerId);

      await load();
      Alert.alert(
        t('Смена передана'),
        tf('{name} поставит её себе в календарь по своей ставке.', { name: given.taken_by }),
      );
    } catch (caught) {
      const said = caught instanceof ApiError ? caught.message : t('Не получилось.');

      await load();
      setError(said);
    } finally {
      setCovering(null);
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

  // Shifts that need covering, with what the person looking can do about
  // each: the push «somebody is ready to take your shift» opens this tab.
  const coverRows = (rota?.entries ?? [])
    .map((entry) => ({ entry, move: coverMove(entry, todayKey()) }))
    .filter(({ move }) => move.kind !== 'none')
    .sort((a, b) => a.entry.date.localeCompare(b.entry.date));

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

        {teamId !== null && coverRows.length > 0 && (
          <View style={styles.offerBox}>
            <Text style={styles.offerTitle}>{t('Ищут замену')}</Text>
            {coverRows.map(({ entry, move }) => (
              <View key={entry.day_shift_id} style={styles.coverItem}>
                <View style={styles.offerRow}>
                  <View style={styles.grow}>
                    <Text style={styles.offerWhen}>
                      {entry.is_mine ? t('Ваша смена') : (names.get(entry.member_id)?.display_name ?? t('кто-то'))}
                      {' · '}
                      {dayLabel(entry.date)}
                    </Text>
                    <Text style={styles.offerWhat}>
                      {entry.shift_name} · {entry.start_time}–{entry.end_time}
                    </Text>
                  </View>
                  {move.kind === 'take' && (
                    <Press
                      style={[styles.yes, covering === entry.day_shift_id && styles.waitingButton]}
                      disabled={covering === entry.day_shift_id}
                      onPress={() =>
                        void coverStep(entry.day_shift_id, () => teamMoves.offerCover(teamId, entry.day_shift_id))
                      }
                    >
                      <Text style={styles.yesText}>{t('Заберу')}</Text>
                    </Press>
                  )}
                  {move.kind === 'take-back' && (
                    <Press
                      style={[styles.no, covering === entry.day_shift_id && styles.waitingButton]}
                      disabled={covering === entry.day_shift_id}
                      onPress={() =>
                        void coverStep(entry.day_shift_id, () => teamMoves.withdrawCover(teamId, move.offerId))
                      }
                    >
                      <Text style={styles.noText}>{t('Отозвать отклик')}</Text>
                    </Press>
                  )}
                </View>

                {move.kind === 'hand-over' && move.offers.length === 0 && (
                  <Text style={styles.hint}>{t('Пока никто не откликнулся.')}</Text>
                )}
                {move.kind === 'hand-over' &&
                  move.offers.map((offer) => (
                    <View key={offer.offer_id} style={styles.offerRow}>
                      <Text style={[styles.offerWhat, styles.grow]}>
                        {tf('Хочет взять: {name}', { name: offer.display_name })}
                      </Text>
                      <Press
                        style={[styles.yes, covering === entry.day_shift_id && styles.waitingButton]}
                        disabled={covering === entry.day_shift_id}
                        onPress={() => void handOver(entry.day_shift_id, offer.offer_id)}
                      >
                        <Text style={styles.yesText}>{t('Отдать')}</Text>
                      </Press>
                    </View>
                  ))}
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
            <View style={styles.moveRow}>
              <Press style={styles.moveButton} onPress={() => setProposing(true)}>
                <Ionicons name="swap-vertical-outline" size={16} color={palette.accent} />
                <Text style={styles.moveButtonText}>{t('Предложить обмен')}</Text>
              </Press>
              <Press style={styles.moveButton} onPress={() => setAskingLeave(true)}>
                <Ionicons name="sunny-outline" size={16} color={palette.accent} />
                <Text style={styles.moveButtonText}>{t('Попросить выходные')}</Text>
              </Press>
            </View>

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

      {teamId !== null && (
        <SwapModal
          open={proposing}
          teamId={teamId}
          entries={rota?.entries ?? []}
          names={names}
          palette={palette}
          onClose={() => setProposing(false)}
          onSent={() => {
            setProposing(false);
            void load();
          }}
        />
      )}

      {teamId !== null && (
        <LeaveModal
          open={askingLeave}
          teamId={teamId}
          palette={palette}
          onClose={() => setAskingLeave(false)}
          onSent={(rows) => {
            setAskingLeave(false);
            setLeave(rows);
            void load();
          }}
        />
      )}
    </>
  );
}

/** Offering a colleague one of your shifts for one of theirs. They agree on their side. */
function SwapModal({
  open,
  teamId,
  entries,
  names,
  palette,
  onClose,
  onSent,
}: {
  open: boolean;
  teamId: number;
  entries: RotaEntry[];
  names: Map<number, RotaMember>;
  palette: Palette;
  onClose: () => void;
  onSent: () => void;
}) {
  const styles = makeStyles(palette);
  const [mine, setMine] = useState<number | null>(null);
  const [theirs, setTheirs] = useState<number | null>(null);
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  useEffect(() => {
    if (!open) return;

    setMine(null);
    setTheirs(null);
    setNote('');
    setFailed(null);
  }, [open]);

  const { ours, theirs: crew } = swapChoices(entries, todayKey());
  const label = (entry: RotaEntry) => `${dayLabel(entry.date)} · ${entry.shift_name} ${entry.start_time}–${entry.end_time}`;

  const send = async () => {
    if (mine === null || theirs === null) return;

    setBusy(true);
    setFailed(null);

    try {
      await teamMoves.proposeSwap(teamId, {
        my_day_shift_id: mine,
        their_day_shift_id: theirs,
        note: note.trim() === '' ? null : note.trim(),
      });
      onSent();
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не отправилось.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal visible={open} animationType="slide" transparent onRequestClose={onClose}>
      <Pressable
        style={styles.backdrop}
        accessibilityRole="button"
        accessibilityLabel={t('Закрыть')}
        onPress={onClose}
      />
      <ScrollView style={styles.tallSheet} contentContainerStyle={styles.tallSheetInner}>
        <Text style={styles.sheetTitle}>{t('Предложить обмен')}</Text>

        <Text style={styles.fieldLabel}>{t('Отдаю')}</Text>
        {ours.length === 0 && <Text style={styles.hint}>{t('Впереди нет ваших смен, которые можно отдать.')}</Text>}
        {ours.map((entry) => (
          <Press
            key={entry.day_shift_id}
            selected={mine === entry.day_shift_id}
            style={[styles.templateRow, mine === entry.day_shift_id && styles.pickOn]}
            onPress={() => setMine(entry.day_shift_id)}
          >
            <Text style={styles.templateTime}>{label(entry)}</Text>
          </Press>
        ))}

        <Text style={styles.fieldLabel}>{t('Беру')}</Text>
        {crew.length === 0 && <Text style={styles.hint}>{t('Ни у кого больше нет смен впереди.')}</Text>}
        {crew.map((entry) => (
          <Press
            key={entry.day_shift_id}
            selected={theirs === entry.day_shift_id}
            style={[styles.templateRow, theirs === entry.day_shift_id && styles.pickOn]}
            onPress={() => setTheirs(entry.day_shift_id)}
          >
            <View style={styles.grow}>
              <Text style={styles.templateName}>{names.get(entry.member_id)?.display_name ?? t('кто-то')}</Text>
              <Text style={styles.templateTime}>{label(entry)}</Text>
            </View>
          </Press>
        ))}

        <Text style={styles.fieldLabel}>{t('Пару слов коллеге')}</Text>
        <TextInput
          style={styles.input}
          value={note}
          onChangeText={setNote}
          maxLength={200}
          placeholder={t('поменяемся? у меня в пятницу поезд')}
          placeholderTextColor={palette.textSecondary}
        />
        <Text style={styles.hint}>
          {t('Когда коллега согласится, обе смены уйдут из обоих календарей, и каждый поставит себе взятую по своей ставке.')}
        </Text>

        {failed !== null && <Text style={styles.error}>{failed}</Text>}

        <Press
          style={[styles.primary, (busy || mine === null || theirs === null) && { opacity: 0.5 }]}
          disabled={busy || mine === null || theirs === null}
          onPress={() => void send()}
        >
          <Text style={styles.primaryText}>{busy ? t('Отправляем…') : t('Отправить предложение')}</Text>
        </Press>
      </ScrollView>
    </Modal>
  );
}

/** Asking for days off: a range and, if the person wants to say, why. A planner answers it. */
function LeaveModal({
  open,
  teamId,
  palette,
  onClose,
  onSent,
}: {
  open: boolean;
  teamId: number;
  palette: Palette;
  onClose: () => void;
  onSent: (rows: Leave[]) => void;
}) {
  const styles = makeStyles(palette);
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  useEffect(() => {
    if (!open) return;

    // A single day is the common ask: both ends start on today.
    setFrom(todayKey());
    setTo(todayKey());
    setReason('');
    setFailed(null);
  }, [open]);

  const send = async () => {
    const problem = leaveProblem(from, to, todayKey());

    if (problem !== null) {
      setFailed(t(problem));

      return;
    }

    setBusy(true);
    setFailed(null);

    try {
      onSent(
        await teamMoves.requestLeave<Leave>(teamId, {
          from,
          to,
          reason: reason.trim() === '' ? null : reason.trim(),
        }),
      );
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не отправилось.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal visible={open} animationType="slide" transparent onRequestClose={onClose}>
      <Pressable
        style={styles.backdrop}
        accessibilityRole="button"
        accessibilityLabel={t('Закрыть')}
        onPress={onClose}
      />
      <ScrollView style={styles.tallSheet} contentContainerStyle={styles.tallSheetInner}>
        <Text style={styles.sheetTitle}>{t('Попросить выходные')}</Text>

        <Text style={styles.fieldLabel}>{t('С какого дня')}</Text>
        <DateField
          value={from}
          palette={palette}
          onChange={(value) => {
            setFrom(value);
            // Moving the start past the end drags the end along.
            if (to < value) setTo(value);
          }}
        />

        <Text style={styles.fieldLabel}>{t('По какой день')}</Text>
        <DateField value={to} palette={palette} onChange={setTo} />

        <Text style={styles.fieldLabel}>{t('Почему, если хотите сказать')}</Text>
        <TextInput
          style={styles.input}
          value={reason}
          onChangeText={setReason}
          maxLength={200}
          placeholderTextColor={palette.textSecondary}
        />
        <Text style={styles.hint}>{t('Заявку увидит тот, кто составляет график, и ответит здесь же.')}</Text>

        {failed !== null && <Text style={styles.error}>{failed}</Text>}

        <Press
          style={[styles.primary, busy && { opacity: 0.5 }]}
          disabled={busy}
          onPress={() => void send()}
        >
          <Text style={styles.primaryText}>{busy ? t('Отправляем…') : t('Отправить заявку')}</Text>
        </Press>
      </ScrollView>
    </Modal>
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
    title: { color: palette.text, fontSize: FontSize['4xl'], fontWeight: '800' },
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
    boardButtonText: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '700' },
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
    rosterEntryTitle: { color: palette.text, fontSize: FontSize.base, fontWeight: '700' },
    rosterEntryHint: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 17, marginTop: 2 },
    grow: { flex: 1 },
    error: { color: palette.danger, fontSize: FontSize.sm },
    lead: { color: palette.textSecondary, fontSize: FontSize.md, lineHeight: 20 },

    card: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 18,
      padding: 16,
      gap: 8,
    },
    cardTitle: { color: palette.text, fontSize: FontSize.xl, fontWeight: '700' },

    teamRow: { gap: 8, paddingVertical: 2 },
    teamChip: {
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 14,
      paddingVertical: 8,
    },
    teamChipOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    teamChipText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600' },
    teamChipTextOn: { color: palette.accentInk },

    offerBox: {
      backgroundColor: palette.accentSoft,
      borderColor: palette.accent,
      borderWidth: 1,
      borderRadius: 18,
      padding: 14,
      gap: 10,
    },
    offerTitle: { color: palette.text, fontSize: FontSize.lg, fontWeight: '700' },
    offerRow: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    offerWhen: { color: palette.text, fontSize: FontSize.md, fontWeight: '700' },
    offerWhat: { color: palette.textSecondary, fontSize: FontSize.xs, marginTop: 2 },
    yes: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingHorizontal: 14,
      paddingVertical: 8,
    },
    yesText: { color: palette.accentInk, fontSize: FontSize.sm, fontWeight: '700' },
    no: { borderColor: palette.border, borderWidth: 1, borderRadius: 999, paddingHorizontal: 12, paddingVertical: 8 },
    noText: { color: palette.textSecondary, fontSize: FontSize.sm },

    sectionTitle: { color: palette.text, fontSize: FontSize.xl, fontWeight: '700', marginTop: 8 },
    coverItem: {
      borderTopColor: palette.border,
      borderTopWidth: StyleSheet.hairlineWidth,
      paddingTop: 10,
      gap: 6,
    },
    waitingButton: { opacity: 0.5 },
    moveRow: { flexDirection: 'row', flexWrap: 'wrap', gap: 8, marginTop: 4 },
    moveButton: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 6,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 13,
      paddingVertical: 8,
    },
    moveButtonText: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '600' },
    pickOn: { borderColor: palette.accent, backgroundColor: palette.accentSoft },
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
    swapWho: { color: palette.text, fontSize: FontSize.md, fontWeight: '700' },
    swapWhat: { color: palette.textSecondary, fontSize: FontSize.sm },
    swapArrow: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '700' },
    swapNote: { color: palette.textSecondary, fontSize: FontSize.xs, fontStyle: 'italic', marginTop: 2 },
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
    dayName: { color: palette.text, fontSize: FontSize.md, fontWeight: '700' },
    dayNameToday: { color: palette.accent },
    block: { color: palette.textSecondary, fontSize: FontSize.xs },
    blockOn: { color: palette.danger, fontWeight: '700' },
    dayEmpty: { color: palette.textSecondary, fontSize: FontSize.xs },
    personRow: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    dot: { width: 8, height: 8, borderRadius: 4 },
    cover: { color: palette.danger, fontSize: FontSize['2xs'] },
    outing: {
      color: palette.textSecondary,
      fontSize: FontSize['2xs'],
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 7,
      paddingVertical: 1,
      overflow: 'hidden',
    },
    personName: { color: palette.text, fontSize: FontSize.md, flex: 1 },
    onlyYou: { opacity: 0.55 },
    switchRow: { flexDirection: 'row', alignItems: 'center', gap: 10 },
    personWhen: { color: palette.textSecondary, fontSize: FontSize.xs },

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
    sheetTitle: { color: palette.text, fontSize: FontSize['2xl'], fontWeight: '800' },
    input: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 12,
      paddingHorizontal: 14,
      paddingVertical: 12,
      color: palette.text,
      fontSize: FontSize.lg,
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
    hint: { color: palette.textSecondary, fontSize: FontSize.xs, lineHeight: 17 },
    fieldLabel: { color: palette.textSecondary, fontSize: FontSize.sm, marginTop: 8 },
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
    segmentText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600' },
    segmentTextOn: { color: palette.accentInk },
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
    ghostRowText: { color: palette.accent, fontSize: FontSize.md, fontWeight: '600' },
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
    templateName: { color: palette.text, fontSize: FontSize.base, fontWeight: '600' },
    templateTime: { color: palette.textSecondary, fontSize: FontSize.sm },

    primary: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingVertical: 14,
      alignItems: 'center',
      marginTop: 6,
    },
    primaryText: { color: palette.accentInk, fontSize: FontSize.base, fontWeight: '700' },
  });
