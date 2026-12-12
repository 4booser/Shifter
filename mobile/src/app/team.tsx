import { Ionicons } from '@expo/vector-icons';
import { useLocalSearchParams, useRouter } from 'expo-router';
import { useCallback, useEffect, useState } from 'react';
import {
  Alert,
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
import { Colors, Palette, FontSize } from '@/constants/theme';
import { api, ApiError } from '@/lib/api';
import { t } from '@/lib/i18n';
import { WorkPlace } from '@/lib/places';
import { actionsFor, codeState, placeChoices, TeamCard, TeamPerson } from '@/lib/team-admin';

/** Somebody waiting to be let in. */
interface JoinRequest {
  id: number;
  display_name: string;
  requested_at: string;
}

const when = (date: Date) =>
  `${String(date.getDate()).padStart(2, '0')}.${String(date.getMonth() + 1).padStart(2, '0')} ${String(date.getHours()).padStart(2, '0')}:${String(date.getMinutes()).padStart(2, '0')}`;

/** Running a team from the phone: its name, the code and the door, who is in it, and which of your places it is. */
export default function TeamScreen() {
  const { teamId } = useLocalSearchParams<{ teamId: string }>();
  const router = useRouter();
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const insets = useSafeAreaInsets();

  const id = Number(teamId);

  const [team, setTeam] = useState<TeamCard | null>(null);
  const [people, setPeople] = useState<TeamPerson[]>([]);
  const [requests, setRequests] = useState<JoinRequest[]>([]);
  const [places, setPlaces] = useState<WorkPlace[]>([]);
  const [name, setName] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [loading, setLoading] = useState(true);

  const base = `/shifter/v1/teams/${id}`;

  const load = useCallback(async () => {
    if (!Number.isFinite(id)) return;

    try {
      const [teams, members, mine] = await Promise.all([
        api<TeamCard[]>('/shifter/v1/teams'),
        api<TeamPerson[]>(`/shifter/v1/teams/${id}/members`),
        // Somebody with no places yet is still somebody with a team.
        api<WorkPlace[]>('/shifter/v1/locations?archived=true').catch((): WorkPlace[] => []),
      ]);

      const found = teams.find((row) => row.id === id) ?? null;

      setTeam(found);
      setName(found?.name ?? '');
      setPeople(members);
      setPlaces(mine);

      // Who waits at the door is for whoever can open it.
      setRequests(
        found !== null && typeof found.join_requests === 'number'
          ? await api<JoinRequest[]>(`/shifter/v1/teams/${id}/requests`).catch((): JoinRequest[] => [])
          : [],
      );
      setError(null);
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не дотянулись до сервера.'));
    } finally {
      setLoading(false);
    }
  }, [id]);

  useEffect(() => {
    void load();
  }, [load]);

  /** One change, then the screen read again: what the server says is what is shown. */
  const run = async (call: () => Promise<unknown>, after?: () => void) => {
    setBusy(true);

    try {
      await call();
      setError(null);
      after?.();
      await load();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не сохранилось.'));
    } finally {
      setBusy(false);
    }
  };

  const confirm = (title: string, message: string, action: string, go: () => void) =>
    Alert.alert(title, message, [
      { text: t('Отмена'), style: 'cancel' },
      { text: action, style: 'destructive', onPress: go },
    ]);

  const me = people.find((person) => person.is_you) ?? null;
  const iOwn = team?.is_owner === true;
  const bound = me?.location_id ?? null;
  const code = codeState(team?.invite_code_expires_at);

  const remove = (person: TeamPerson) =>
    confirm(
      t('Исключить из команды?'),
      `${person.display_name}: ${t('с доски уйдут смены впереди, отметки «не могу» и заявки этого человека. Код сменится.')}`,
      t('Исключить'),
      () => void run(() => api(`${base}/members/${person.user_id}`, { method: 'DELETE' })),
    );

  const handOver = (person: TeamPerson) =>
    confirm(
      t('Передать команду?'),
      `${person.display_name} — ${t('новый владелец: код, вход и доска перейдут в новые руки. Вы останетесь в команде.')}`,
      t('Передать'),
      () => void run(() => api(`${base}/owner`, { method: 'POST', body: { user_id: person.user_id } })),
    );

  const leave = () =>
    confirm(
      t('Выйти из команды?'),
      iOwn && people.length > 1
        ? t('Команда перейдёт менеджеру, а если его нет — тому, кто в ней дольше всех.')
        : iOwn
          ? t('Вы в ней один — с вашим выходом команда исчезнет.')
          : t('Ваши смены впереди на доске и заявки уйдут вместе с вами.'),
      t('Выйти'),
      () => void run(() => api(`${base}/me`, { method: 'DELETE' }), () => router.back()),
    );

  const remove_team = () =>
    confirm(
      t('Удалить команду?'),
      t('График, доска, общак и всё остальное команды исчезнут у всех. Это не отменить.'),
      t('Удалить'),
      () => void run(() => api(base, { method: 'DELETE' }), () => router.back()),
    );

  return (
    <View style={[styles.screen, { paddingTop: insets.top }]}>
      <View style={styles.head}>
        <Press accessibilityLabel={t('Закрыть')} onPress={() => router.back()} hitSlop={12}>
          <Ionicons name="chevron-down" size={22} color={palette.textSecondary} />
        </Press>
        <Text style={styles.title} numberOfLines={1}>
          {team?.name ?? t('Команда')}
        </Text>
      </View>

      {loading ? (
        <Loading colour={palette.backgroundElement} rows={4} height={86} />
      ) : (
        <ScrollView contentContainerStyle={styles.content}>
          {error !== null && <Text style={styles.error}>{error}</Text>}

          {/* ==== The name and the door: the owner's ==== */}
          {iOwn && team !== null && (
            <View style={styles.card}>
              <Text style={styles.cardTitle}>{t('Название')}</Text>
              <View style={styles.row}>
                <TextInput
                  style={[styles.input, styles.grow]}
                  value={name}
                  maxLength={60}
                  onChangeText={setName}
                  placeholderTextColor={palette.textSecondary}
                />
                <Press
                  style={[styles.primary, (busy || name.trim() === '' || name.trim() === team.name) && styles.dim]}
                  disabled={busy || name.trim() === '' || name.trim() === team.name}
                  onPress={() => void run(() => api(base, { method: 'PUT', body: { name: name.trim() } }))}
                >
                  <Text style={styles.primaryText}>{t('Сохранить')}</Text>
                </Press>
              </View>

              {team.invite_code !== null && (
                <>
                  <Text style={styles.cardTitle}>{t('Код приглашения')}</Text>
                  <View style={styles.row}>
                    <Text style={[styles.code, styles.grow]} selectable>
                      {team.invite_code}
                    </Text>
                    <Press
                      style={[styles.quiet, busy && styles.dim]}
                      disabled={busy}
                      onPress={() => void run(() => api(`${base}/code`, { method: 'POST', body: {} }))}
                    >
                      <Text style={styles.quietText}>{t('Новый код')}</Text>
                    </Press>
                  </View>
                  {code !== null && (
                    <Text style={styles.hint}>
                      {code.open
                        ? `${t('Действует до')} ${when(code.until)}. ${t('Код живёт неделю, новый начинает новую.')}`
                        : t('Срок кода вышел. Выпустите новый, чтобы впустить людей.')}
                    </Text>
                  )}
                </>
              )}

              {typeof team.join_approval === 'boolean' && (
                <View style={styles.row}>
                  <Text style={[styles.lead, styles.grow]}>{t('Впускать только после одобрения')}</Text>
                  <Switch
                    value={team.join_approval}
                    disabled={busy}
                    onValueChange={(value) =>
                      void run(() => api(`${base}/approval`, { method: 'PUT', body: { required: value } }))
                    }
                  />
                </View>
              )}
            </View>
          )}

          {/* ==== Who is at the door ==== */}
          {requests.length > 0 && (
            <View style={styles.card}>
              <Text style={styles.cardTitle}>{t('Просятся в команду')}</Text>
              {requests.map((request) => (
                <View key={request.id} style={styles.row}>
                  <Text style={[styles.lead, styles.grow]} numberOfLines={1}>
                    {request.display_name}
                  </Text>
                  <Press
                    style={[styles.primary, busy && styles.dim]}
                    disabled={busy}
                    onPress={() =>
                      void run(() => api(`${base}/requests/${request.id}/approve`, { method: 'POST', body: {} }))
                    }
                  >
                    <Text style={styles.primaryText}>{t('Впустить')}</Text>
                  </Press>
                  <Press
                    style={[styles.quiet, busy && styles.dim]}
                    disabled={busy}
                    onPress={() => void run(() => api(`${base}/requests/${request.id}`, { method: 'DELETE' }))}
                  >
                    <Text style={styles.quietText}>{t('Отказать')}</Text>
                  </Press>
                </View>
              ))}
            </View>
          )}

          {/* ==== Who is in it ==== */}
          <View style={styles.card}>
            <Text style={styles.cardTitle}>{t('Кто в команде')}</Text>
            {people.map((person) => {
              const can = actionsFor(person, iOwn);

              return (
                <View key={person.user_id} style={styles.person}>
                  <View style={styles.row}>
                    <View style={[styles.dot, { backgroundColor: person.colour }]} />
                    <Text style={[styles.lead, styles.grow]} numberOfLines={1}>
                      {person.display_name}
                      {person.is_you ? t(' · вы') : ''}
                    </Text>
                    {person.is_owner && <Text style={styles.badge}>{t('владелец')}</Text>}
                    {!person.is_owner && person.is_manager && <Text style={styles.badge}>{t('менеджер')}</Text>}
                  </View>
                  {(can.remove || can.handOver || can.manager) && (
                    <View style={styles.actions}>
                      {can.manager && (
                        <Press
                          style={[styles.quiet, busy && styles.dim]}
                          disabled={busy}
                          onPress={() =>
                            void run(() =>
                              api(`${base}/planner/members/${person.user_id}/manager`, {
                                method: 'PUT',
                                body: { is_manager: !person.is_manager },
                              }),
                            )
                          }
                        >
                          <Text style={styles.quietText}>
                            {person.is_manager ? t('Снять с доски') : t('Дать доску')}
                          </Text>
                        </Press>
                      )}
                      {can.handOver && (
                        <Press style={[styles.quiet, busy && styles.dim]} disabled={busy} onPress={() => handOver(person)}>
                          <Text style={styles.quietText}>{t('Сделать владельцем')}</Text>
                        </Press>
                      )}
                      {can.remove && (
                        <Press style={[styles.quiet, busy && styles.dim]} disabled={busy} onPress={() => remove(person)}>
                          <Text style={[styles.quietText, styles.danger]}>{t('Исключить')}</Text>
                        </Press>
                      )}
                    </View>
                  )}
                </View>
              );
            })}
          </View>

          {/* ==== Which of your places this team is ==== */}
          {me !== null && (
            <View style={styles.card}>
              <Text style={styles.cardTitle}>{t('Какое это ваше место')}</Text>
              <Text style={styles.hint}>
                {bound === null
                  ? t('Не выбрано: команда видит ваши смены со всех мест. Если у вас есть вторая работа, выберите место этой команды.')
                  : t('Команда видит только смены этого места: в графике, в часах, в общаке и в обменах.')}
              </Text>
              <View style={styles.chips}>
                <Press
                  selected={bound === null}
                  style={[styles.chip, bound === null && styles.chipOn]}
                  disabled={busy}
                  onPress={() =>
                    void run(() => api(`${base}/me/location`, { method: 'PUT', body: { location_id: null } }))
                  }
                >
                  <Text style={[styles.chipText, bound === null && styles.chipTextOn]}>{t('Все места')}</Text>
                </Press>
                {placeChoices(places, bound).map((place) => (
                  <Press
                    selected={bound === place.id}
                    key={place.id}
                    style={[styles.chip, bound === place.id && styles.chipOn]}
                    disabled={busy}
                    onPress={() =>
                      void run(() => api(`${base}/me/location`, { method: 'PUT', body: { location_id: place.id } }))
                    }
                  >
                    <Text style={[styles.chipText, bound === place.id && styles.chipTextOn]}>{place.name}</Text>
                  </Press>
                ))}
              </View>
            </View>
          )}

          {/* ==== Going ==== */}
          <View style={styles.card}>
            <Press style={[styles.quiet, busy && styles.dim]} disabled={busy} onPress={leave}>
              <Text style={[styles.quietText, styles.danger]}>{t('Выйти из команды')}</Text>
            </Press>
            {iOwn && (
              <Press style={[styles.quiet, busy && styles.dim]} disabled={busy} onPress={remove_team}>
                <Text style={[styles.quietText, styles.danger]}>{t('Удалить команду')}</Text>
              </Press>
            )}
          </View>
        </ScrollView>
      )}
    </View>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    head: { flexDirection: 'row', alignItems: 'center', gap: 12, padding: 14 },
    title: { flex: 1, color: palette.text, fontSize: FontSize['2xl'], fontWeight: '800', letterSpacing: -0.4 },
    content: { padding: 14, gap: 12, paddingBottom: 44 },
    error: { color: palette.danger, fontSize: FontSize.md },
    card: {
      backgroundColor: palette.backgroundElement,
      borderRadius: 16,
      borderWidth: 1,
      borderColor: palette.border,
      padding: 14,
      gap: 10,
    },
    cardTitle: { color: palette.text, fontSize: FontSize.lg, fontWeight: '800' },
    hint: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 17 },
    lead: { color: palette.text, fontSize: FontSize.base, fontWeight: '600' },
    input: {
      backgroundColor: palette.background,
      borderRadius: 12,
      borderWidth: 1,
      borderColor: palette.border,
      paddingHorizontal: 12,
      paddingVertical: 10,
      color: palette.text,
      fontSize: FontSize.lg,
    },
    code: { color: palette.text, fontSize: FontSize['2xl'], fontWeight: '800', letterSpacing: 4 },
    grow: { flex: 1 },
    row: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    person: { gap: 6, paddingVertical: 4 },
    actions: { flexDirection: 'row', flexWrap: 'wrap', gap: 6, paddingLeft: 18 },
    dot: { width: 10, height: 10, borderRadius: 5 },
    badge: {
      color: palette.textSecondary,
      fontSize: FontSize['2xs'],
      fontWeight: '700',
      textTransform: 'uppercase',
    },
    primary: {
      backgroundColor: palette.accent,
      borderRadius: 12,
      paddingHorizontal: 14,
      paddingVertical: 10,
      alignItems: 'center',
    },
    primaryText: { color: palette.accentInk, fontWeight: '700', fontSize: FontSize.md },
    quiet: {
      borderRadius: 12,
      borderWidth: 1,
      borderColor: palette.border,
      paddingHorizontal: 12,
      paddingVertical: 8,
      alignItems: 'center',
    },
    quietText: { color: palette.text, fontWeight: '600', fontSize: FontSize.sm },
    danger: { color: palette.danger },
    dim: { opacity: 0.5 },
    chips: { flexDirection: 'row', flexWrap: 'wrap', gap: 8 },
    chip: {
      paddingHorizontal: 12,
      paddingVertical: 7,
      borderRadius: 999,
      borderWidth: 1,
      borderColor: palette.border,
    },
    chipOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    chipText: { color: palette.textSecondary, fontSize: FontSize.sm, fontWeight: '600' },
    chipTextOn: { color: palette.accentInk },
  });
