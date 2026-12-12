import { Ionicons } from '@expo/vector-icons';
import { useRouter } from 'expo-router';
import { useCallback, useEffect, useState } from 'react';
import {
  ActivityIndicator,
  KeyboardAvoidingView,
  Modal,
  Platform,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  useColorScheme,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Press } from '@/components/motion';
import { useAutoStart } from '@/store/autostart';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { api, ApiError } from '@/lib/api';
import { WEEK_NAMES } from '@/lib/calendar';
import { EventKind, EventTemplate, money, rateLine, ShiftTemplate } from '@/lib/types';
import { t } from '@/lib/i18n';
import {
  toggleWeekday,
  toWeekHours,
  toWeekRows,
  WeekRow,
  weekRowsLine,
  weekRowsProblem,
} from '@/lib/week-rows';
import { ColourPicker } from '@/components/colour-picker';
import { buzz } from '@/lib/haptics';

interface Place {
  id: number;
  name: string;
  colour: string;
  archived: boolean;
}

// The week was missing here, so a weekly template opened as hourly and saving it without touching anything…
type Period = 'hour' | 'day' | 'week' | 'month';

const PERIOD_LABEL: Record<Period, string> = {
  hour: 'за час',
  day: 'за смену',
  week: 'в неделю',
  month: 'в месяц',
};

/** The shift palette, editable from the phone. */
export default function TemplatesScreen() {
  const router = useRouter();
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const insets = useSafeAreaInsets();

  const [templates, setTemplates] = useState<ShiftTemplate[] | null>(null);
  const [eventTypes, setEventTypes] = useState<EventTemplate[]>([]);
  const [places, setPlaces] = useState<Place[]>([]);
  const [editing, setEditing] = useState<ShiftTemplate | 'new' | null>(null);
  const [editingEvent, setEditingEvent] = useState<EventTemplate | 'new' | null>(null);
  const [error, setError] = useState<string | null>(null);

  const autoRules = useAutoStart((state) => state.rules);
  const setAutoRule = useAutoStart((state) => state.setRule);
  const setAutoStop = useAutoStart((state) => state.setStop);
  const hydrateAuto = useAutoStart((state) => state.hydrate);

  useEffect(() => {
    void hydrateAuto();
  }, [hydrateAuto]);

  /** "18:00" ± minutes, clamped to the day. */
  const nudge = (time: string, delta: number): string => {
    const [hours, minutes] = time.split(':').map(Number);
    const total = Math.max(0, Math.min(23 * 60 + 59, hours * 60 + minutes + delta));

    return `${String(Math.floor(total / 60)).padStart(2, '0')}:${String(total % 60).padStart(2, '0')}`;
  };

  const load = useCallback(async () => {
    try {
      const [shifts, locations, events] = await Promise.all([
        api<ShiftTemplate[]>('/shifter/v1/shifts'),
        api<Place[]>('/shifter/v1/locations'),
        api<EventTemplate[]>('/shifter/v1/event-templates'),
      ]);

      setTemplates(shifts);
      setEventTypes(events);
      setPlaces(locations.filter((place) => !place.archived));
      setError(null);
    } catch (caught) {
      setTemplates([]);
      setError(caught instanceof ApiError ? caught.message : t('Не дотянулись до сервера.'));
    }
  }, []);

  useEffect(() => {
    void load();
  }, [load]);

  const archive = async (template: ShiftTemplate, value: boolean) => {
    try {
      await api(`/shifter/v1/shifts/${template.id}/archived?value=${value}`, {
        method: 'POST',
        body: {},
      });
      await load();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не получилось.'));
    }
  };

  const live = (templates ?? []).filter((template) => !template.archived);
  const archived = (templates ?? []).filter((template) => template.archived);

  return (
    <>
      <ScrollView
        style={styles.screen}
        contentContainerStyle={[styles.content, { paddingTop: insets.top + 12 }]}
      >
        <View style={styles.head}>
          <Text style={styles.title}>{t('Смены')}</Text>
          <Press accessibilityLabel={t('Закрыть')} hitSlop={12} onPress={() => router.back()}>
            <Ionicons name="close" size={26} color={palette.textSecondary} />
          </Press>
        </View>

        <Text style={styles.lead}>{t('Шаблон — это одна ваша смена целиком: часы, ставка, перерыв. Поставили на день — он посчитался сам.')}</Text>

        {templates === null && <ActivityIndicator color={palette.accent} />}
        {error !== null && <Text style={styles.error}>{error}</Text>}

        {live.map((template) => {
          const auto = autoRules.find((rule) => rule.shiftId === template.id);
          const weekLine = weekRowsLine(template.week_hours ?? [], t);

          return (
            <View key={template.id} style={styles.cardStack}>
              <Press style={styles.card} onPress={() => setEditing(template)}>
                <Text style={styles.cardEmoji}>{template.symbol ?? '🕐'}</Text>
                <View style={styles.grow}>
                  <Text style={styles.cardName}>{template.name}</Text>
                  <Text style={styles.cardMeta}>
                    {template.start_time.slice(0, 5)}–{template.end_time.slice(0, 5)} ·{' '}
                    {rateLine(template)}
                  </Text>
                  {weekLine !== '' && <Text style={styles.cardMeta}>{weekLine}</Text>}
                </View>
                <Ionicons name="chevron-forward" size={18} color={palette.textSecondary} />
              </Press>

              {/* Starts itself, at the hour they chose — or by the button, as
                  always. Only on days the calendar actually plans it. */}
              <View style={styles.autoRow}>
                <Press
                  style={styles.autoToggle}
                  onPress={() =>
                    setAutoRule(
                      template.id,
                      auto?.at == null ? template.start_time.slice(0, 5) : null,
                    )
                  }
                >
                  <Ionicons
                    name={auto?.at == null ? 'play-circle-outline' : 'play-circle'}
                    size={18}
                    color={auto?.at == null ? palette.textSecondary : palette.accent}
                  />
                  <Text style={[styles.autoText, auto?.at != null && { color: palette.accent }]}>
                    {auto?.at == null
                      ? t('Запускать саму в день по плану')
                      : `${t('Начнётся сама в')} ${auto.at}`}
                  </Text>
                </Press>

                {auto?.at != null && (
                  <View style={styles.autoTimes}>
                    {[-30, -15, 15, 30].map((delta) => (
                      <Press
                        key={delta}
                        style={styles.autoNudge}
                        onPress={() => setAutoRule(template.id, nudge(auto.at!, delta))}
                      >
                        <Text style={styles.autoNudgeText}>
                          {delta > 0 ? `+${delta}` : delta}
                        </Text>
                      </Press>
                    ))}
                  </View>
                )}
              </View>

              {/* …and the hour it closes itself. */}
              <View style={styles.autoRow}>
                <Press
                  style={styles.autoToggle}
                  onPress={() =>
                    setAutoStop(
                      template.id,
                      auto?.stopAt == null ? template.end_time.slice(0, 5) : null,
                    )
                  }
                >
                  <Ionicons
                    name={auto?.stopAt == null ? 'stop-circle-outline' : 'stop-circle'}
                    size={18}
                    color={auto?.stopAt == null ? palette.textSecondary : palette.accent}
                  />
                  <Text style={[styles.autoText, auto?.stopAt != null && { color: palette.accent }]}>
                    {auto?.stopAt == null
                      ? t('Закрывать саму по часам')
                      : `${t('Закроется сама в')} ${auto.stopAt}`}
                  </Text>
                </Press>

                {auto?.stopAt != null && (
                  <View style={styles.autoTimes}>
                    {[-30, -15, 15, 30].map((delta) => (
                      <Press
                        key={delta}
                        style={styles.autoNudge}
                        onPress={() => setAutoStop(template.id, nudge(auto.stopAt!, delta))}
                      >
                        <Text style={styles.autoNudgeText}>
                          {delta > 0 ? `+${delta}` : delta}
                        </Text>
                      </Press>
                    ))}
                  </View>
                )}
              </View>

              {/* A rule has no weekday: a day on hours of its own goes by those. */}
              {weekLine !== '' && (auto?.at != null || auto?.stopAt != null) && (
                <Text style={styles.autoHint}>{t('Только в дни с обычными часами')}</Text>
              )}
            </View>
          );
        })}

        <Press style={styles.addRow} onPress={() => setEditing('new')}>
          <Ionicons name="add-circle-outline" size={20} color={palette.accent} />
          <Text style={styles.addText}>{t('Новая смена')}</Text>
        </Press>

        <Text style={styles.section}>{t('События')}</Text>
        <Text style={styles.lead}>
          {t('Всё, что не работа: английский, вождение, зал. У события есть время и трата — она считается отдельно от заработка.')}
        </Text>

        {eventTypes
          .filter((entry) => !entry.archived)
          .map((entry) => (
            <Press key={entry.id} style={styles.card} onPress={() => setEditingEvent(entry)}>
              <Text style={styles.cardEmoji}>{entry.symbol ?? '📌'}</Text>
              <View style={styles.grow}>
                <Text style={styles.cardName}>{entry.name}</Text>
                <Text style={styles.cardMeta}>
                  {[
                    entry.start_time === null
                      ? t('весь день')
                      : `${entry.start_time}–${entry.end_time}`,
                    entry.cost === null ? null : `−${money(entry.cost)}`,
                  ]
                    .filter((part) => part !== null)
                    .join(' · ')}
                </Text>
              </View>
              <Ionicons name="chevron-forward" size={18} color={palette.textSecondary} />
            </Press>
          ))}

        <Press style={styles.addRow} onPress={() => setEditingEvent('new')}>
          <Ionicons name="add-circle-outline" size={20} color={palette.accent} />
          <Text style={styles.addText}>{t('Новое событие')}</Text>
        </Press>

        {archived.length > 0 && (
          <>
            <Text style={styles.section}>{t('В архиве')}</Text>
            {archived.map((template) => (
              <View key={template.id} style={[styles.card, styles.cardDim]}>
                <Text style={styles.cardEmoji}>{template.symbol ?? '🕐'}</Text>
                <View style={styles.grow}>
                  <Text style={styles.cardName}>{template.name}</Text>
                  <Text style={styles.cardMeta}>
                    {template.start_time.slice(0, 5)}–{template.end_time.slice(0, 5)}
                  </Text>
                </View>
                <Press hitSlop={8} onPress={() => void archive(template, false)}>
                  <Text style={styles.restore}>{t('Вернуть')}</Text>
                </Press>
              </View>
            ))}
          </>
        )}
      </ScrollView>

      <EventTypeEditor
        editing={editingEvent}
        palette={palette}
        onClose={() => setEditingEvent(null)}
        onSaved={() => {
          setEditingEvent(null);
          void load();
        }}
      />

      <TemplateEditor
        editing={editing}
        places={places}
        palette={palette}
        onClose={() => setEditing(null)}
        onSaved={() => {
          setEditing(null);
          void load();
        }}
        onArchive={(template) => {
          setEditing(null);
          void archive(template, true);
        }}
      />
    </>
  );
}

/** One kind of non-working thing: «английский», «вождение», the gym. */
function EventTypeEditor({
  editing,
  palette,
  onClose,
  onSaved,
}: {
  editing: EventTemplate | 'new' | null;
  palette: Palette;
  onClose: () => void;
  onSaved: () => void;
}) {
  const styles = makeStyles(palette);
  const item = editing === 'new' || editing === null ? null : editing;

  const [name, setName] = useState('');
  const [symbol, setSymbol] = useState('');
  const [colour, setColour] = useState(EVENT_COLOURS[0]);
  const [kind, setKind] = useState<EventKind>('ordinary');
  const [timed, setTimed] = useState(true);
  const [start, setStart] = useState('19:00');
  const [end, setEnd] = useState('20:30');
  const [cost, setCost] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  useEffect(() => {
    if (editing === null) return;

    setFailed(null);
    setName(item?.name ?? '');
    setSymbol(item?.symbol ?? '');
    setColour(item?.colour ?? EVENT_COLOURS[0]);
    setKind(item?.kind ?? 'ordinary');
    setTimed(item === null ? true : item.start_time !== null);
    setStart(item?.start_time ?? '19:00');
    setEnd(item?.end_time ?? '20:30');
    // An empty box is "not counted", a zero is "it was free this time". The
    // two are different answers and the server keeps them apart.
    setCost(item?.cost === null || item === undefined || item === null ? '' : `${item.cost}`);
  }, [editing, item]);

  const save = async () => {
    if (name.trim() === '') {
      setFailed(t('У события должно быть название.'));

      return;
    }

    setBusy(true);
    setFailed(null);

    const body = {
      name: name.trim(),
      symbol: symbol.trim() === '' ? null : symbol.trim(),
      colour,
      kind,
      start_time: timed ? start : null,
      end_time: timed ? end : null,
      cost: cost.trim() === '' ? null : Number(cost.replace(',', '.')),
    };

    try {
      if (item === null) await api('/shifter/v1/event-templates', { method: 'POST', body });
      else await api(`/shifter/v1/event-templates/${item.id}`, { method: 'PUT', body });

      onSaved();
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не сохранилось.'));
    } finally {
      setBusy(false);
    }
  };

  const remove = async () => {
    if (item === null) return;

    setBusy(true);

    try {
      await api(`/shifter/v1/event-templates/${item.id}`, { method: 'DELETE' });
      onSaved();
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не получилось.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal visible={editing !== null} animationType="slide" onRequestClose={onClose}>
      <KeyboardAvoidingView
        style={styles.screen}
        behavior={Platform.OS === 'ios' ? 'padding' : undefined}
      >
        <ScrollView contentContainerStyle={styles.editor}>
          <View style={styles.head}>
            <Text style={styles.title}>
              {item === null ? t('Новое событие') : t('Событие')}
            </Text>
            <Press accessibilityLabel={t('Закрыть')} hitSlop={12} onPress={onClose}>
              <Ionicons name="close" size={26} color={palette.textSecondary} />
            </Press>
          </View>

          <View style={styles.row}>
            <View style={styles.grow}>
              <Text style={styles.fieldLabel}>{t('Название')}</Text>
              <TextInput
                style={styles.input}
                value={name}
                onChangeText={setName}
                maxLength={40}
                placeholder={t('Английский')}
                placeholderTextColor={palette.textSecondary}
              />
            </View>
            <View style={{ width: 84 }}>
              <Text style={styles.fieldLabel}>{t('Значок')}</Text>
              <TextInput
                style={[styles.input, { textAlign: 'center' }]}
                value={symbol}
                onChangeText={setSymbol}
                maxLength={4}
                placeholder="📚"
                placeholderTextColor={palette.textSecondary}
              />
            </View>
          </View>

          <Text style={styles.fieldLabel}>{t('Цвет')}</Text>
          <View style={styles.swatches}>
            {EVENT_COLOURS.map((value) => (
              <Press
                selected={colour === value} accessibilityLabel={`${t('Цвет')} ${value}`}
                key={value}
                style={[
                  styles.swatch,
                  { backgroundColor: value },
                  colour === value && styles.swatchOn,
                ]}
                onPress={() => setColour(value)}
              >
                <Ionicons
                  name="checkmark"
                  size={16}
                  color={colour === value ? '#fff' : 'transparent'}
                />
              </Press>
            ))}
          </View>

          <Press style={styles.toggleRow} onPress={() => setTimed((was) => !was)}>
            <Ionicons
              name={timed ? 'checkbox' : 'square-outline'}
              size={22}
              color={timed ? palette.accent : palette.textSecondary}
            />
            <Text style={styles.toggleText}>{t('Проходит в определённое время')}</Text>
          </Press>

          {timed && (
            <View style={styles.row}>
              <View style={styles.grow}>
                <Text style={styles.fieldLabel}>{t('Начало')}</Text>
                <TextInput
                  style={styles.input}
                  value={start}
                  onChangeText={setStart}
                  placeholder="19:00"
                  placeholderTextColor={palette.textSecondary}
                />
              </View>
              <View style={styles.grow}>
                <Text style={styles.fieldLabel}>{t('Конец')}</Text>
                <TextInput
                  style={styles.input}
                  value={end}
                  onChangeText={setEnd}
                  placeholder="20:30"
                  placeholderTextColor={palette.textSecondary}
                />
              </View>
            </View>
          )}

          <Text style={styles.fieldLabel}>{t('Стоит за раз')}</Text>
          <TextInput
            style={styles.input}
            value={cost}
            onChangeText={setCost}
            keyboardType="decimal-pad"
            placeholder={t('Пусто — не считаем')}
            placeholderTextColor={palette.textSecondary}
          />
          <Text style={styles.hint}>
            {t('Считается отдельно от заработка — из него не вычитается.')}
          </Text>

          <Text style={styles.fieldLabel}>{t('Тип')}</Text>
          <View style={styles.segmentRow}>
            {(['ordinary', 'vacation', 'sick', 'dayoff'] as EventKind[]).map((value) => (
              <Press
                selected={kind === value}
                key={value}
                style={[styles.segment, kind === value && styles.segmentOn]}
                onPress={() => setKind(value)}
              >
                <Text style={[styles.segmentText, kind === value && styles.segmentTextOn]}>
                  {t(KIND_LABEL[value])}
                </Text>
              </Press>
            ))}
          </View>
          <Text style={styles.hint}>
            {t('Отпуск и больничный не сбивают темп заработка, обычные события — считаются как есть.')}
          </Text>

          {failed !== null && <Text style={styles.error}>{failed}</Text>}

          <Press
            style={[styles.primary, busy && { opacity: 0.6 }]}
            disabled={busy}
            onPress={() => void save()}
          >
            <Text style={styles.primaryText}>{busy ? t('Сохраняем…') : t('Сохранить')}</Text>
          </Press>

          {item !== null && (
            <Press style={styles.ghost} disabled={busy} onPress={() => void remove()}>
              <Text style={styles.ghostText}>{t('Удалить')}</Text>
            </Press>
          )}
        </ScrollView>
      </KeyboardAvoidingView>
    </Modal>
  );
}

/** The same six the web offers, so a palette made there looks the same here. */
const EVENT_COLOURS = ['#38BDF8', '#22C55E', '#FF5C7A', '#A855F7', '#FFA53D', '#64748B'];

const KIND_LABEL: Record<EventKind, string> = {
  ordinary: 'Обычное',
  vacation: 'Отпуск',
  sick: 'Больничный',
  dayoff: 'Выходной',
};

/** One template. */
function TemplateEditor({
  editing,
  places,
  palette,
  onClose,
  onSaved,
  onArchive,
}: {
  editing: ShiftTemplate | 'new' | null;
  places: Place[];
  palette: Palette;
  onClose: () => void;
  onSaved: () => void;
  onArchive: (template: ShiftTemplate) => void;
}) {
  const styles = makeStyles(palette);
  const template = editing === 'new' || editing === null ? null : editing;

  const [name, setName] = useState('');
  const [symbol, setSymbol] = useState('');
  const [start, setStart] = useState('18:00');
  const [end, setEnd] = useState('02:00');
  const [period, setPeriod] = useState<Period>('hour');
  const [amount, setAmount] = useState('');
  const [percent, setPercent] = useState('');
  const [pooled, setPooled] = useState(false);
  const [poolShare, setPoolShare] = useState('');
  const [breakMinutes, setBreakMinutes] = useState('');
  const [shiftColour, setShiftColour] = useState<string | null>(null);
  const [paintsDay, setPaintsDay] = useState(false);
  const [placeId, setPlaceId] = useState<number | null>(null);
  const [weekRows, setWeekRows] = useState<WeekRow[]>([]);
  const [autoClock, setAutoClock] = useState(true);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);

  // The advert somebody is copying the terms out of.
  const [advert, setAdvert] = useState('');
  const [reading, setReading] = useState(false);

  const readAdvert = async () => {
    setReading(true);

    try {
      const read = await api<{
        pay_amount: number | null;
        pay_period: string | null;
        percent: number | null;
        start: string | null;
        end: string | null;
        break_minutes: number | null;
      }>('/shifter/v1/advert/read', { body: { text: advert } });

      // Only what the advert actually said; blanks stay blank.
      if (read.pay_amount !== null) setAmount(`${read.pay_amount}`);
      if (read.pay_period !== null && read.pay_period in PERIOD_LABEL)
        setPeriod(read.pay_period as Period);
      if (read.percent !== null) setPercent(`${read.percent}`);
      if (read.start !== null) setStart(read.start);
      if (read.end !== null) setEnd(read.end);
      if (read.break_minutes !== null) setBreakMinutes(`${read.break_minutes}`);
    } catch {
      setFailed(t('Объявление не разобралось — заполните руками.'));
    } finally {
      setReading(false);
    }
  };

  useEffect(() => {
    if (editing === null) return;

    setFailed(null);
    setAdvert('');
    setName(template?.name ?? '');
    setSymbol(template?.symbol ?? '');
    setStart(template?.start_time.slice(0, 5) ?? '18:00');
    setEnd(template?.end_time.slice(0, 5) ?? '02:00');
    setPeriod(
      template !== null && template.salary_period in PERIOD_LABEL
        ? (template.salary_period as Period)
        : 'hour',
    );
    setAmount(template === null ? '' : `${template.salary_amount}`);
    setPercent(template?.revenue_percent === null || template === null ? '' : `${template.revenue_percent}`);
    setPooled(template?.tip_source === 'pool');
    setPoolShare(
      template?.tip_pool_percent === null || template === null ? '' : `${template.tip_pool_percent}`,
    );
    setBreakMinutes(template === null || template.break_minutes === 0 ? '' : `${template.break_minutes}`);
    setShiftColour(template?.colour ?? null);
    setPaintsDay(template?.paints_day ?? false);
    setPlaceId(template?.location_id ?? null);
    setWeekRows(toWeekRows(template?.week_hours ?? []));
    setAutoClock(template?.auto_clock ?? true);
  }, [editing, template]);

  const save = async () => {
    if (name.trim() === '') {
      setFailed(t('У смены должно быть название.'));

      return;
    }

    const problem = weekRowsProblem(weekRows);

    if (problem !== null) {
      setFailed(t(problem));

      return;
    }

    setBusy(true);
    setFailed(null);

    const body = {
      name: name.trim(),
      symbol: symbol.trim() === '' ? null : symbol.trim(),
      location_id: placeId,
      start_time: start,
      end_time: end,
      salary_period: period,
      salary_amount: Number(amount.replace(',', '.')) || 0,
      break_minutes: Number(breakMinutes) || 0,
      // Carried, not cleared.
      colour: shiftColour,
      paints_day: paintsDay,
      revenue_percent: percent.trim() === '' ? null : Number(percent.replace(',', '.')),
      tip_source: pooled ? 'pool' : 'personal',
      tip_pool_percent:
        pooled && poolShare.trim() !== '' ? Number(poolShare.replace(',', '.')) : null,
      // Always the whole list: an empty one is what clears it.
      week_hours: toWeekHours(weekRows),
      auto_clock: autoClock,
    };

    try {
      if (template === null) await api('/shifter/v1/shifts', { method: 'POST', body });
      else await api(`/shifter/v1/shifts/${template.id}`, { method: 'PUT', body });

      onSaved();
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не сохранилось.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal visible={editing !== null} animationType="slide" onRequestClose={onClose}>
      <KeyboardAvoidingView
        style={styles.screen}
        behavior={Platform.OS === 'ios' ? 'padding' : undefined}
      >
        <ScrollView contentContainerStyle={styles.editor}>
          <View style={styles.head}>
            <Text style={styles.title}>{template === null ? t('Новая смена') : t('Смена')}</Text>
            <Press accessibilityLabel={t('Закрыть')} hitSlop={12} onPress={onClose}>
              <Ionicons name="close" size={26} color={palette.textSecondary} />
            </Press>
          </View>

          {/* The terms are already written in the advert; retyping them is the step half of people skip — and then the… */}
          {template === null && (
            <View style={styles.advertBox}>
              <Text style={styles.fieldLabel}>{t('Или вставьте объявление')}</Text>
              <TextInput
                style={[styles.input, styles.advertInput]}
                multiline
                value={advert}
                onChangeText={setAdvert}
                placeholder={t('Бармен, смены 10:00–22:00, 250 грн/час, 5% с бара')}
                placeholderTextColor={palette.textSecondary}
              />
              <Press
                style={[styles.advertRead, (reading || advert.trim() === '') && { opacity: 0.5 }]}
                disabled={reading || advert.trim() === ''}
                onPress={() => void readAdvert()}
              >
                <Text style={styles.advertReadText}>
                  {reading ? t('Разбираем…') : t('Заполнить из объявления')}
                </Text>
              </Press>
            </View>
          )}

          <View style={styles.row}>
            <View style={styles.grow}>
              <Text style={styles.fieldLabel}>{t('Название')}</Text>
              <TextInput
                style={styles.input}
                value={name}
                onChangeText={setName}
                maxLength={40}
                placeholder={t("Ночь")}
                placeholderTextColor={palette.textSecondary}
              />
            </View>
            <View style={{ width: 84 }}>
              <Text style={styles.fieldLabel}>{t('Значок')}</Text>
              <TextInput
                style={[styles.input, { textAlign: 'center' }]}
                value={symbol}
                onChangeText={setSymbol}
                maxLength={4}
                placeholder="🌙"
                placeholderTextColor={palette.textSecondary}
              />
            </View>
          </View>

          <View style={styles.row}>
            <View style={styles.grow}>
              <Text style={styles.fieldLabel}>{t('Начало')}</Text>
              <TextInput
                style={styles.input}
                value={start}
                onChangeText={setStart}
                placeholder="18:00"
                placeholderTextColor={palette.textSecondary}
              />
            </View>
            <View style={styles.grow}>
              <Text style={styles.fieldLabel}>{t('Конец')}</Text>
              <TextInput
                style={styles.input}
                value={end}
                onChangeText={setEnd}
                placeholder="02:00"
                placeholderTextColor={palette.textSecondary}
              />
            </View>
          </View>

          <WeekHoursRows
            rows={weekRows}
            start={start}
            end={end}
            palette={palette}
            onChange={setWeekRows}
          />

          <Press
            style={styles.toggleRow}
            onPress={() => {
              buzz.choose();
              setAutoClock((was) => !was);
            }}
          >
            <Ionicons
              name={autoClock ? 'checkbox' : 'square-outline'}
              size={22}
              color={autoClock ? palette.accent : palette.textSecondary}
            />
            <View style={styles.grow}>
              <Text style={styles.toggleText}>{t('Открывать и закрывать смену самой по графику')}</Text>
              <Text style={styles.toggleHint}>
                {t('Смена начнётся и закончится сама, даже если телефон в шкафчике. Время можно поправить в дне.')}
              </Text>
            </View>
          </Press>

          <Text style={styles.fieldLabel}>{t('Платят')}</Text>
          <View style={styles.segmentRow}>
            {(Object.keys(PERIOD_LABEL) as Period[]).map((value) => (
              <Press
                selected={period === value}
                key={value}
                style={[styles.segment, period === value && styles.segmentOn]}
                onPress={() => setPeriod(value)}
              >
                <Text style={[styles.segmentText, period === value && styles.segmentTextOn]}>
                  {t(PERIOD_LABEL[value])}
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

          <Text style={styles.fieldLabel}>{t('Неоплачиваемый перерыв, мин')}</Text>
          <TextInput
            style={styles.input}
            value={breakMinutes}
            onChangeText={setBreakMinutes}
            keyboardType="numeric"
            placeholder="0"
            placeholderTextColor={palette.textSecondary}
          />

          {/* The shift's own colour, and whether the calendar wears it. */}
          <Text style={styles.fieldLabel}>{t('Цвет смены')}</Text>
          <ColourPicker palette={palette} value={shiftColour} onPick={setShiftColour} />

          <Press
            style={styles.toggleRow}
            onPress={() => {
              buzz.choose();
              setPaintsDay((was) => !was);
            }}
          >
            <Ionicons
              name={paintsDay ? 'color-fill' : 'color-fill-outline'}
              size={20}
              color={paintsDay ? palette.accent : palette.textSecondary}
            />
            <View style={styles.grow}>
              <Text style={styles.toggleText}>{t('Красить день этим цветом')}</Text>
              <Text style={styles.toggleHint}>
                {t('Каждый день с этой сменой станет таким. День, покрашенный вручную, останется вашим.')}
              </Text>
            </View>
          </Press>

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
            <TextInput
              style={styles.input}
              value={poolShare}
              onChangeText={setPoolShare}
              keyboardType="numeric"
              placeholder={t("Ваша доля, %")}
              placeholderTextColor={palette.textSecondary}
            />
          )}

          {places.length > 0 && (
            <>
              <Text style={styles.fieldLabel}>{t('Место работы')}</Text>
              <View style={styles.placeRow}>
                <Press
                  selected={placeId === null}
                  style={[styles.place, placeId === null && styles.placeOn]}
                  onPress={() => setPlaceId(null)}
                >
                  <Text style={[styles.placeText, placeId === null && styles.placeTextOn]}>{t('без места')}</Text>
                </Press>
                {places.map((place) => (
                  <Press
                    selected={placeId === place.id}
                    key={place.id}
                    style={[styles.place, placeId === place.id && styles.placeOn]}
                    onPress={() => setPlaceId(place.id)}
                  >
                    <Text style={[styles.placeText, placeId === place.id && styles.placeTextOn]}>
                      {place.name}
                    </Text>
                  </Press>
                ))}
              </View>
            </>
          )}

          {failed !== null && <Text style={styles.error}>{failed}</Text>}

          <Press
            style={[styles.primary, busy && { opacity: 0.6 }]}
            disabled={busy}
            onPress={() => void save()}
          >
            <Text style={styles.primaryText}>{busy ? t('Сохраняем…') : t('Сохранить')}</Text>
          </Press>

          {template !== null && (
            <>
              <Press style={styles.ghost} onPress={() => onArchive(template)}>
                <Text style={styles.ghostText}>{t('Убрать в архив')}</Text>
              </Press>
              <Text style={styles.hint}>{t('Архив не мешает работе, но сохраняет всё заработанное этой сменой.')}</Text>
            </>
          )}
        </ScrollView>
      </KeyboardAvoidingView>
    </Modal>
  );
}

/** The weekdays that run other hours: one row per pair of times, and a weekday lives in one row. */
function WeekHoursRows({
  rows,
  start,
  end,
  palette,
  onChange,
}: {
  rows: WeekRow[];
  /** The main time, which a new row starts from and every other day keeps. */
  start: string;
  end: string;
  palette: Palette;
  onChange: (rows: WeekRow[]) => void;
}) {
  const styles = makeStyles(palette);

  const setTime = (at: number, change: Partial<WeekRow>) =>
    onChange(rows.map((row, index) => (index === at ? { ...row, ...change } : row)));

  const addRow = () => {
    buzz.choose();
    onChange([...rows, { days: [], start, end }]);
  };

  if (rows.length === 0) {
    return (
      <Press style={styles.toggleRow} onPress={addRow}>
        <Ionicons name="calendar-outline" size={21} color={palette.textSecondary} />
        <View style={styles.grow}>
          <Text style={styles.toggleText}>{t('Другие часы по дням недели')}</Text>
          <Text style={styles.toggleHint}>{t('Например, пятница до 23:00, а выходные с 13:00.')}</Text>
        </View>
      </Press>
    );
  }

  return (
    <>
      <Text style={styles.fieldLabel}>{t('Другие часы по дням недели')}</Text>

      {rows.map((row, at) => (
        <View key={at} style={styles.weekRow}>
          <View style={styles.weekDays}>
            {WEEK_NAMES.map((day, index) => {
              const on = row.days.includes(index + 1);

              return (
                <Press
                  checked={on}
                  key={day}
                  style={[styles.weekDay, on && styles.weekDayOn]}
                  haptic={false}
                  accessibilityLabel={t(day)}
                  onPress={() => {
                    buzz.choose();
                    onChange(toggleWeekday(rows, at, index + 1));
                  }}
                >
                  <Text style={[styles.weekDayText, on && styles.weekDayTextOn]}>{t(day)}</Text>
                </Press>
              );
            })}
          </View>

          <View style={styles.weekTimes}>
            <TextInput
              style={[styles.input, styles.grow]}
              value={row.start}
              onChangeText={(value) => setTime(at, { start: value })}
              placeholder={start}
              placeholderTextColor={palette.textSecondary}
            />
            <TextInput
              style={[styles.input, styles.grow]}
              value={row.end}
              onChangeText={(value) => setTime(at, { end: value })}
              placeholder={end}
              placeholderTextColor={palette.textSecondary}
            />
            <Press
              hitSlop={8}
              accessibilityLabel={t('Удалить')}
              onPress={() => {
                buzz.choose();
                onChange(rows.filter((_, index) => index !== at));
              }}
            >
              <Ionicons name="close-circle" size={22} color={palette.textSecondary} />
            </Press>
          </View>
        </View>
      ))}

      <Press style={styles.weekAdd} onPress={addRow}>
        <Ionicons name="add" size={16} color={palette.accent} />
        <Text style={styles.weekAddText}>{t('Ещё дни')}</Text>
      </Press>

      <Text style={styles.toggleHint}>{t('Остальные дни')} — {start}–{end}</Text>
    </>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    content: { padding: 18, paddingBottom: 44, gap: 10 },
    editor: { padding: 20, paddingTop: 56, paddingBottom: 48, gap: 8 },
    head: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
    title: { color: palette.text, fontSize: FontSize['3xl'], fontWeight: '800' },
    grow: { flex: 1 },
    row: { flexDirection: 'row', gap: 10 },
    lead: { color: palette.textSecondary, fontSize: FontSize.md, lineHeight: 20, marginBottom: 4 },
    hint: { color: palette.textSecondary, fontSize: FontSize.xs, lineHeight: 17, textAlign: 'center' },
    error: { color: palette.danger, fontSize: FontSize.sm },
    section: { color: palette.text, fontSize: FontSize.lg, fontWeight: '700', marginTop: 12 },

    cardStack: { gap: 0 },
    advertBox: { gap: 6, marginBottom: 4 },
    advertInput: { minHeight: 64, textAlignVertical: 'top' },
    advertRead: {
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 12,
      paddingVertical: 9,
      alignItems: 'center',
    },
    advertReadText: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '600' },
    autoRow: {
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'space-between',
      paddingHorizontal: 6,
      paddingBottom: 10,
      marginTop: -6,
    },
    autoToggle: { flexDirection: 'row', alignItems: 'center', gap: 6, paddingVertical: 4 },
    autoText: { color: palette.textSecondary, fontSize: FontSize.sm },
    autoHint: {
      color: palette.textSecondary,
      fontSize: FontSize.xs,
      paddingHorizontal: 6,
      paddingBottom: 10,
      marginTop: -8,
    },
    autoTimes: { flexDirection: 'row', gap: 4 },
    autoNudge: {
      paddingHorizontal: 8,
      paddingVertical: 3,
      borderRadius: 8,
      borderWidth: 1,
      borderColor: palette.border,
    },
    autoNudgeText: { color: palette.textSecondary, fontSize: FontSize.xs },

    card: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 12,
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 16,
      paddingHorizontal: 14,
      paddingVertical: 12,
    },
    cardDim: { opacity: 0.6 },
    cardEmoji: { fontSize: FontSize['3xl'] },
    cardName: { color: palette.text, fontSize: FontSize.lg, fontWeight: '700' },
    cardMeta: { color: palette.textSecondary, fontSize: FontSize.sm, marginTop: 2 },
    restore: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '600' },

    addRow: {
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 8,
      borderColor: palette.accent,
      borderWidth: 1,
      backgroundColor: palette.accentSoft,
      borderRadius: 999,
      paddingVertical: 13,
      marginTop: 4,
    },
    addText: { color: palette.accent, fontSize: FontSize.base, fontWeight: '700' },

    fieldLabel: { color: palette.textSecondary, fontSize: FontSize.sm, marginTop: 8 },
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

    segmentRow: { flexDirection: 'row', gap: 8 },
    swatches: { flexDirection: 'row', gap: 8, flexWrap: 'wrap' },
    swatch: {
      width: 38,
      height: 38,
      borderRadius: 12,
      alignItems: 'center',
      justifyContent: 'center',
      borderWidth: 2,
      borderColor: 'transparent',
    },
    swatchOn: { borderColor: palette.text },
    toggleRow: { flexDirection: 'row', alignItems: 'center', gap: 10, marginTop: 4 },
    toggleText: { color: palette.text, fontSize: FontSize.md },
    toggleHint: { color: palette.textSecondary, fontSize: FontSize.xs, lineHeight: 16, marginTop: 2 },
    weekRow: {
      gap: 8,
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 14,
      padding: 10,
    },
    weekDays: { flexDirection: 'row', gap: 4 },
    weekDay: {
      flex: 1,
      alignItems: 'center',
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 10,
      paddingVertical: 9,
    },
    weekDayOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    weekDayText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600' },
    weekDayTextOn: { color: palette.accentInk },
    weekTimes: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    weekAdd: { flexDirection: 'row', alignItems: 'center', gap: 4, paddingVertical: 4 },
    weekAddText: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '600' },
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

    placeRow: { flexDirection: 'row', flexWrap: 'wrap', gap: 8 },
    place: {
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 14,
      paddingVertical: 8,
    },
    placeOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    placeText: { color: palette.text, fontSize: FontSize.sm },
    placeTextOn: { color: palette.accentInk },

    primary: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingVertical: 15,
      alignItems: 'center',
      marginTop: 18,
    },
    primaryText: { color: palette.accentInk, fontSize: FontSize.lg, fontWeight: '700' },
    ghost: {
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 13,
      alignItems: 'center',
      marginTop: 12,
    },
    ghostText: { color: palette.danger, fontSize: FontSize.md, fontWeight: '600' },
  });
