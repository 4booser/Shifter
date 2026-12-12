import { Ionicons } from '@expo/vector-icons';
import * as DocumentPicker from 'expo-document-picker';
import { File } from 'expo-file-system';
import { useRouter } from 'expo-router';
import { useMemo, useState } from 'react';
import {
  ActivityIndicator,
  ScrollView,
  StyleSheet,
  Text,
  useColorScheme,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Press } from '@/components/motion';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { api } from '@/lib/api';
import { IcsOccurrence, readIcs, splitAtToday } from '@/lib/ics';
import { IcsEvent, IcsShift, Placed, placeIcs } from '@/lib/ics-placing';
import { todayKey } from '@/lib/calendar';
import { t } from '@/lib/i18n';
import { ShiftTemplate } from '@/lib/types';

/** «2026-12-03» as «03.12.2026». */
const dayOf = (date: string) => `${date.slice(8)}.${date.slice(5, 7)}.${date.slice(0, 4)}`;

/** Google Calendar → the rota, on the phone: the same small reader the web uses (mirrored, tested), the same… */
type Fate = { kind: 'skip' } | { kind: 'shift'; templateId: number } | { kind: 'event' };

export default function ImportIcsScreen() {
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const router = useRouter();
  const insets = useSafeAreaInsets();

  const [templates, setTemplates] = useState<ShiftTemplate[]>([]);
  const [parsed, setParsed] = useState<ReturnType<typeof readIcs> | null>(null);
  const [fates, setFates] = useState<Record<string, Fate>>({});
  /** The file as read on this day: which of its dates are gone by is decided against it. */
  const [today, setToday] = useState(todayKey);
  /** Whether the days already gone come in too. Only when a person says so: on the calendar they count as worked. */
  const [withPast, setWithPast] = useState(false);
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  const split = useMemo(() => splitAtToday(parsed?.occurrences ?? [], today), [parsed, today]);

  const groups = useMemo(() => {
    const map = new Map<string, IcsOccurrence[]>();

    for (const item of withPast ? [...split.past, ...split.coming] : split.coming) {
      map.set(item.summary, [...(map.get(item.summary) ?? []), item]);
    }

    return [...map.entries()];
  }, [split, withPast]);

  const pick = async () => {
    setError(null);
    setDone(null);

    const picked = await DocumentPicker.getDocumentAsync({
      type: ['text/calendar', 'application/octet-stream', '*/*'],
      copyToCacheDirectory: true,
    });

    if (picked.canceled || picked.assets.length === 0) return;

    try {
      const text = await new File(picked.assets[0].uri).text();
      const now = todayKey();
      const read = readIcs(text, { today: now });
      const known = await api<ShiftTemplate[]>('/shifter/v1/shifts?archived=false');

      setTemplates(known);
      setToday(now);
      setWithPast(false);
      setParsed(read);

      const guesses: Record<string, Fate> = {};

      for (const [summary] of new Map(read.occurrences.map((o) => [o.summary, true]))) {
        const match = known.find(
          (template) => template.name.toLocaleLowerCase() === summary.toLocaleLowerCase(),
        );

        guesses[summary] = match !== undefined
          ? { kind: 'shift', templateId: match.id }
          : { kind: 'event' };
      }

      setFates(guesses);
    } catch {
      setError(t('Файл не прочитался как календарь.'));
    }
  };

  const apply = async () => {
    // A second press while the first is still writing would write it all again.
    if (parsed === null || busy) return;

    const shifts: IcsShift[] = [];
    const events: IcsEvent[] = [];

    for (const [summary, items] of groups) {
      const fate = fates[summary] ?? { kind: 'skip' };

      for (const item of items) {
        if (fate.kind === 'shift') shifts.push({ date: item.date, templateId: fate.templateId });
        else if (fate.kind === 'event') events.push({ name: summary, date: item.date, start: item.start, end: item.end });
      }
    }

    setBusy(true);
    setError(null);
    setDone(null);

    const placed = await placeIcs(api, shifts, events);

    setBusy(false);

    // «Смены — добавлено: 2, уже были: 5»: every entry of the file is in one of the counts.
    const tally = (label: string, part: Placed) =>
      `${label} — ${t('добавлено')}: ${part.added}, ${t('уже были')}: ${part.already}${
        part.failed > 0 ? `, ${t('не удалось')}: ${part.failed}` : ''
      }`;
    const said = `${tally(t('Смены'), placed.shifts)} · ${tally(t('События'), placed.events)}`;

    // Nothing went out: the calendar could not be read. Said as what it is.
    if (placed.unread === true) {
      setError(t('Нужна сеть: не смогли узнать, что уже стоит в календаре, поэтому ничего не записали. Попробуйте ещё раз со связью.'));

      return;
    }

    // Short of the whole: the file stays, and the same press finishes the job,
    // since what did land is found there and left alone.
    if (placed.shifts.failed + placed.events.failed > 0) {
      setError(`${t('Не всё разложилось — проверьте календарь.')} ${said}`);

      return;
    }

    setDone(said);
    // Put away once it is in, so there is nothing left to press for it twice.
    setParsed(null);
    setFates({});
  };

  return (
    <ScrollView
      style={styles.screen}
      contentContainerStyle={[styles.content, { paddingTop: insets.top + 12 }]}
    >
      <View style={styles.headerRow}>
        <Text style={styles.title}>{t('Импорт из календаря')}</Text>
        <Press accessibilityLabel={t('Закрыть')} onPress={() => router.back()} hitSlop={10}>
          <Ionicons name="close" size={24} color={palette.textSecondary} />
        </Press>
      </View>

      <Text style={styles.hint}>
        {t('Выгрузите Google/Apple календарь в .ics и выберите файл. Ничего не применится, пока вы не скажете.')}
      </Text>

      <Press style={styles.pickButton} onPress={() => void pick()}>
        <Ionicons name="document-outline" size={18} color={palette.accentInk} />
        <Text style={styles.pickText}>{t('Выбрать .ics файл')}</Text>
      </Press>

      {error !== null && <Text style={styles.error}>{error}</Text>}
      {done !== null && <Text style={styles.done}>{done}</Text>}

      {parsed !== null && parsed.unparsed.length > 0 && (
        <Text style={styles.hint}>
          {t('Не разобрали повторение у')}: {parsed.unparsed.join(', ')}. {t('Честно пропущены, а не угаданы.')}
        </Text>
      )}

      {parsed !== null && parsed.clipped.length > 0 && (
        <Text style={styles.hint}>
          {t('Повторяющиеся события разложены на даты')} {dayOf(parsed.window.from)}–{dayOf(parsed.window.to)}:{' '}
          {parsed.clipped.join(', ')}. {t('Даты позже появятся, если импортировать файл ещё раз ближе к ним.')}
        </Text>
      )}

      {parsed !== null && parsed.older > 0 && (
        <Text style={styles.hint}>
          {t('Старые записи — это история, их не переносим. Файл читаем с')} {dayOf(parsed.window.from)}.{' '}
          {t('Пропущено записей')}: {parsed.older}.
        </Text>
      )}

      {split.past.length > 0 && (
        <Press style={[styles.group, styles.pastRow]} onPress={() => setWithPast(!withPast)}>
          <Ionicons
            name={withPast ? 'checkbox' : 'square-outline'}
            size={22}
            color={withPast ? palette.accent : palette.textSecondary}
          />
          <View style={styles.pastText}>
            <Text style={styles.groupName}>
              {t('Ещё и прошедшие дни')} · {split.past.length} {t('дн.')}, {t('начиная с')} {dayOf(split.past[0].date)}
            </Text>
            <Text style={styles.hint}>{t('Смена на прошедший день считается отработанной, вместе с её деньгами.')}</Text>
          </View>
        </Press>
      )}

      {groups.map(([summary, items]) => {
        const fate = fates[summary] ?? { kind: 'skip' };
        const usual = items.find((item) => item.start !== null);

        return (
          <View key={summary} style={styles.group}>
            <View style={styles.groupHead}>
              <Text style={styles.groupName} numberOfLines={1}>{summary}</Text>
              <Text style={styles.groupMeta}>
                {items.length} {t('дн.')}
                {usual?.start != null ? ` · ${usual.start}${usual.end !== null ? `–${usual.end}` : ''}` : ''}
              </Text>
            </View>
            <View style={styles.fates}>
              {templates.map((template) => (
                <Press
                  selected={fate.kind === 'shift' && fate.templateId === template.id}
                  key={template.id}
                  style={[
                    styles.fate,
                    fate.kind === 'shift' && fate.templateId === template.id && styles.fateOn,
                  ]}
                  onPress={() => setFates({ ...fates, [summary]: { kind: 'shift', templateId: template.id } })}
                >
                  <Text
                    style={[
                      styles.fateText,
                      fate.kind === 'shift' && fate.templateId === template.id && styles.fateTextOn,
                    ]}
                  >
                    {template.name}
                  </Text>
                </Press>
              ))}
              <Press
                selected={fate.kind === 'event'}
                style={[styles.fate, fate.kind === 'event' && styles.fateOn]}
                onPress={() => setFates({ ...fates, [summary]: { kind: 'event' } })}
              >
                <Text style={[styles.fateText, fate.kind === 'event' && styles.fateTextOn]}>
                  {t('Событие')}
                </Text>
              </Press>
              <Press
                selected={fate.kind === 'skip'}
                style={[styles.fate, fate.kind === 'skip' && styles.fateOn]}
                onPress={() => setFates({ ...fates, [summary]: { kind: 'skip' } })}
              >
                <Text style={[styles.fateText, fate.kind === 'skip' && styles.fateTextOn]}>
                  {t('Пропустить')}
                </Text>
              </Press>
            </View>
          </View>
        );
      })}

      {groups.length > 0 && (
        <Press style={styles.applyButton} disabled={busy} onPress={() => void apply()}>
          {busy ? (
            <ActivityIndicator color={palette.accentInk} />
          ) : (
            <Text style={styles.applyText}>{t('Разложить по календарю')}</Text>
          )}
        </Press>
      )}
    </ScrollView>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    content: { padding: 16, paddingBottom: 48, gap: 10 },
    headerRow: { flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center' },
    title: { color: palette.text, fontSize: FontSize['3xl'], fontWeight: '800' },
    hint: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 17 },
    error: { color: palette.danger, fontSize: FontSize.sm },
    done: { color: palette.good, fontSize: FontSize.sm, fontWeight: '700' },
    pickButton: {
      flexDirection: 'row',
      gap: 8,
      backgroundColor: palette.accent,
      borderRadius: 12,
      paddingVertical: 12,
      alignItems: 'center',
      justifyContent: 'center',
    },
    pickText: { color: palette.accentInk, fontSize: FontSize.base, fontWeight: '700' },
    group: { backgroundColor: palette.backgroundElement, borderRadius: 14, padding: 12, gap: 8 },
    groupHead: { flexDirection: 'row', justifyContent: 'space-between', alignItems: 'baseline', gap: 8 },
    groupName: { color: palette.text, fontSize: FontSize.base, fontWeight: '700', flex: 1 },
    pastRow: { flexDirection: 'row', alignItems: 'flex-start' },
    pastText: { flex: 1, gap: 2 },
    groupMeta: { color: palette.textSecondary, fontSize: FontSize.xs, fontVariant: ['tabular-nums'] },
    fates: { flexDirection: 'row', flexWrap: 'wrap', gap: 6 },
    fate: { borderRadius: 999, paddingHorizontal: 11, paddingVertical: 6, backgroundColor: palette.background },
    fateOn: { backgroundColor: palette.accent },
    fateText: { color: palette.textSecondary, fontSize: FontSize.sm },
    fateTextOn: { color: palette.accentInk, fontWeight: '700' },
    applyButton: {
      backgroundColor: palette.accent,
      borderRadius: 12,
      paddingVertical: 13,
      alignItems: 'center',
    },
    applyText: { color: palette.accentInk, fontSize: FontSize.base, fontWeight: '700' },
  });
