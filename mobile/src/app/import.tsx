import { Ionicons } from '@expo/vector-icons';
import * as ImagePicker from 'expo-image-picker';
import { useRouter } from 'expo-router';
import { useEffect, useState } from 'react';
import {
  ActivityIndicator,
  Image,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  useColorScheme,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Press } from '@/components/motion';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { api, ApiError, upload } from '@/lib/api';
import { askPhotoConsent, needsPhotoConsent } from '@/lib/consents';
import { currentMonth, monthLabel } from '@/lib/calendar';
import { placeIcs } from '@/lib/ics-placing';
import { Draft, marked, ParsedRow, ScheduleRead, standingOn } from '@/lib/photo-rows';
import { hoursOn, ShiftTemplate } from '@/lib/types';
import { t } from '@/lib/i18n';

/** «2026-12-03» as «03.12.2026». */
const dayOf = (date: string) => `${date.slice(8)}.${date.slice(5, 7)}.${date.slice(0, 4)}`;

const NAME_KEY = 'shifter.rota-name';

/** The rota photographed on the wall becomes a month on the calendar. */
export default function ImportScreen() {
  const router = useRouter();
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const insets = useSafeAreaInsets();

  const month = currentMonth();

  const [name, setName] = useState('');
  const [photo, setPhoto] = useState<ImagePicker.ImagePickerAsset | null>(null);
  const [templates, setTemplates] = useState<ShiftTemplate[]>([]);
  const [drafts, setDrafts] = useState<Draft[] | null>(null);
  /** Whether the server has said what stands on the days read off the photo. Nothing is offered for placing until it has. */
  const [checked, setChecked] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  // What the press did, said once it is done: as the web says it, and as the calendar file says it here.
  const [done, setDone] = useState<string | null>(null);

  useEffect(() => {
    void (async () => {
      try {
        const shifts = await api<ShiftTemplate[]>('/shifter/v1/shifts');

        setTemplates(shifts.filter((item) => !item.archived));
      } catch {
        setError(t('Не дотянулись до сервера.'));
      }
    })();
  }, []);

  const pick = async (from: 'camera' | 'library') => {
    const permission =
      from === 'camera'
        ? await ImagePicker.requestCameraPermissionsAsync()
        : await ImagePicker.requestMediaLibraryPermissionsAsync();

    if (!permission.granted) {
      setError(
        from === 'camera'
          ? t('Без доступа к камере снять график не получится.')
          : t('Без доступа к галерее фото не выбрать.'),
      );

      return;
    }

    const result =
      from === 'camera'
        ? await ImagePicker.launchCameraAsync({ quality: 0.7 })
        : await ImagePicker.launchImageLibraryAsync({ quality: 0.7, mediaTypes: ['images'] });

    if (result.canceled) return;

    setPhoto(result.assets[0]);
    setDrafts(null);
    setError(null);
    setDone(null);
  };

  /**
   * Times first, then the name: two bars can share a name, not a shift. A
   * date outside the month asked about is left unchosen whatever it matches,
   * so it is placed only by somebody who looked at it.
   */
  const matchTemplate = (row: ParsedRow): number | null => {
    if (row.outside === true) return null;

    return (
      (row.start === null
        ? undefined
        : templates.find((item) => {
            const hours = hoursOn(item, row.date);

            return hours.start_time === row.start && hours.end_time === row.end;
          })?.id) ??
      templates.find((item) => item.name.toLowerCase() === row.name.toLowerCase())?.id ??
      null
    );
  };

  const recognise = async () => {
    if (photo === null || name.trim() === '') return;

    setBusy(true);
    setError(null);

    try {
      const form = new FormData();

      // React Native's FormData takes the file by descriptor, not by blob.
      form.append('photo', {
        uri: photo.uri,
        name: photo.fileName ?? 'rota.jpg',
        type: photo.mimeType ?? 'image/jpeg',
      } as unknown as Blob);
      form.append('employee', name.trim());
      form.append('year', `${month.year}`);
      form.append('month', `${month.month}`);

      const data = await upload<ScheduleRead>('/shifter/v1/import/schedule', form);
      const standing = await standingOn(api, data.days);

      // The rows are kept either way: reading the photo is the part that
      // costs, and a check that failed can be asked again.
      setChecked(standing !== null);
      setDrafts(
        data.days.map((row) =>
          marked({ ...row, templateId: matchTemplate(row), conflict: false, kept: false }, standing ?? new Map()),
        ),
      );
    } catch (caught) {
      // Asked rather than refused: the photo waits while the account says
      // whether it may go out to be read, and goes once it has.
      if (needsPhotoConsent(caught)) {
        setBusy(false);

        if (await askPhotoConsent()) await recognise();

        return;
      }

      setError(
        caught instanceof ApiError && caught.status === 404
          ? t('Чтение фото на этом сервере не включено.')
          : caught instanceof ApiError
            ? caught.message
            : t('Не смогли прочитать фото.'),
      );
    } finally {
      setBusy(false);
    }
  };

  const recheck = async () => {
    if (drafts === null) return;

    setBusy(true);

    const standing = await standingOn(api, drafts);

    setBusy(false);

    if (standing === null) return;

    setChecked(true);
    // Over the rows as they are now: a shift picked while waiting stays picked.
    setDrafts((current) => (current ?? []).map((row) => marked(row, standing)));
  };

  const chosen = (drafts ?? []).filter((row) => row.templateId !== null && !row.conflict);

  const choose = (index: number, templateId: number | null) =>
    setDrafts((rows) => (rows ?? []).map((item, at) => (at === index ? { ...item, templateId } : item)));

  const apply = async () => {
    // A second press while the first is still writing would write it all again.
    if (busy) return;

    setBusy(true);
    setError(null);

    // The server's own stroke, as the calendar file and the brush use: it adds
    // the shift to the day as the server has it and takes nothing off, and it
    // counts a shift on a day gone by as worked. A failed row does not take
    // the others with it.
    const placed = await placeIcs(
      api,
      chosen.map((row) => ({ date: row.date, templateId: row.templateId as number })),
      [],
    );

    setBusy(false);

    if (placed.unread === true) {
      setError(t('Нужна сеть: не смогли узнать, что уже стоит в календаре, поэтому ничего не записали. Попробуйте ещё раз со связью.'));

      return;
    }

    // The rows marked «day is taken» were left out before the run, and are part of what happened to the photo.
    const taken = (drafts ?? []).filter((row) => row.conflict).length;
    const said = `${t('добавлено')}: ${placed.shifts.added}, ${t('уже были')}: ${placed.shifts.already + taken}`;

    // Short of the whole: the rows stay as read, and the same press tries
    // again. What did land is found there and left alone.
    if (placed.shifts.failed > 0) {
      setError(`${t('Не всё записалось — проверьте календарь.')} ${said}, ${t('не удалось')}: ${placed.shifts.failed}`);

      return;
    }

    setDone(`${t('Записано')}. ${said}`);
  };

  return (
    <ScrollView style={styles.screen} contentContainerStyle={[styles.content, { paddingTop: insets.top + 12 }]}>
      <View style={styles.head}>
        <Text style={styles.title}>{t('График с фото')}</Text>
        <Press accessibilityLabel={t('Закрыть')} hitSlop={12} onPress={() => router.back()}>
          <Ionicons name="close" size={26} color={palette.textSecondary} />
        </Press>
      </View>

      <Text style={styles.lead}>
        {t('Снимите график со стены — разберём его на смены за')} {monthLabel(month).toLowerCase()}{' '}
        {t('и покажем, что нашли. Ничего не запишется, пока вы не посмотрите список.')}
      </Text>

      <Text style={styles.fieldLabel}>{t('Как вы записаны в графике')}</Text>
      <TextInput
        style={styles.input}
        value={name}
        onChangeText={setName}
        placeholder={t("Иванов, или АБ")}
        placeholderTextColor={palette.textSecondary}
        autoCapitalize="words"
      />

      {photo !== null && <Image source={{ uri: photo.uri }} style={styles.preview} />}

      <View style={styles.pickRow}>
        <Press style={styles.pickButton} onPress={() => void pick('camera')}>
          <Ionicons name="camera-outline" size={20} color={palette.accent} />
          <Text style={styles.pickText}>{t('Снять')}</Text>
        </Press>
        <Press style={styles.pickButton} onPress={() => void pick('library')}>
          <Ionicons name="images-outline" size={20} color={palette.accent} />
          <Text style={styles.pickText}>{t('Из галереи')}</Text>
        </Press>
      </View>

      {error !== null && <Text style={styles.error}>{error}</Text>}

      {done !== null ? (
        <>
          <Text style={styles.done}>{done}</Text>
          <Press style={styles.primary} onPress={() => router.back()}>
            <Text style={styles.primaryText}>{t('Готово')}</Text>
          </Press>
        </>
      ) : drafts === null ? (
        <Press
          style={[
            styles.primary,
            (photo === null || busy || name.trim() === '') && styles.primaryOff,
          ]}
          disabled={photo === null || busy || name.trim() === ''}
          onPress={() => void recognise()}
        >
          {busy ? (
            <ActivityIndicator color={palette.accentInk} />
          ) : (
            <Text style={styles.primaryText}>{t('Прочитать график')}</Text>
          )}
        </Press>
      ) : (
        <>
          <Text style={styles.sectionTitle}>
            {drafts.length === 0 ? t('Ничего не нашли') : `${t('Нашли смен')}: ${drafts.length}`}
          </Text>

          {drafts.map((row, index) => (
            <View key={`${row.date}-${index}`} style={[styles.row, (row.conflict || row.outside === true) && styles.rowWarn]}>
              <View style={styles.rowHead}>
                <View style={styles.grow}>
                  <Text style={styles.rowDate}>{dayOf(row.date)}</Text>
                  <Text style={styles.rowMeta}>
                    {row.name}
                    {row.name === '' ? '' : ' · '}
                    {row.start === null ? t('время ?') : `${row.start}–${row.end}`}
                  </Text>
                  {row.outside === true && (
                    <Text style={styles.rowWarnText}>{t('Не в этом месяце — проверьте дату, прежде чем ставить.')}</Text>
                  )}
                  {row.kept && <Text style={styles.rowWarnText}>{t('Есть чаевые, продажи или заметка — они останутся.')}</Text>}
                </View>
                {row.conflict && <Text style={styles.rowSkip}>{t('день занят')}</Text>}
              </View>

              {!row.conflict && (
                <View style={styles.fates}>
                  {templates.map((template) => (
                    <Press
                      selected={row.templateId === template.id}
                      key={template.id}
                      style={[styles.fate, row.templateId === template.id && styles.fateOn]}
                      onPress={() => choose(index, template.id)}
                    >
                      <Text style={[styles.fateText, row.templateId === template.id && styles.fateTextOn]}>
                        {template.name}
                      </Text>
                    </Press>
                  ))}
                  <Press
                    selected={row.templateId === null}
                    style={[styles.fate, row.templateId === null && styles.fateOn]}
                    onPress={() => choose(index, null)}
                  >
                    <Text style={[styles.fateText, row.templateId === null && styles.fateTextOn]}>
                      {t('Пропустить')}
                    </Text>
                  </Press>
                </View>
              )}
            </View>
          ))}

          {checked ? (
            <Press
              style={[styles.primary, (chosen.length === 0 || busy) && styles.primaryOff]}
              disabled={chosen.length === 0 || busy}
              onPress={() => void apply()}
            >
              {busy ? (
                <ActivityIndicator color={palette.accentInk} />
              ) : (
                <Text style={styles.primaryText}>
                  {t('Записать в календарь')} · {chosen.length}
                </Text>
              )}
            </Press>
          ) : (
            <>
              <Text style={styles.error}>
                {t('Не смогли проверить, на каких из этих дней уже есть смены. Пока это неизвестно, ничего не ставим.')}
              </Text>
              <Press style={[styles.primary, busy && styles.primaryOff]} disabled={busy} onPress={() => void recheck()}>
                <Text style={styles.primaryText}>{t('Проверить ещё раз')}</Text>
              </Press>
            </>
          )}
        </>
      )}
    </ScrollView>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    content: { padding: 20, paddingBottom: 48, gap: 10 },
    head: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
    title: { color: palette.text, fontSize: FontSize['3xl'], fontWeight: '800' },
    lead: { color: palette.textSecondary, fontSize: FontSize.md, lineHeight: 20, marginBottom: 4 },
    grow: { flex: 1 },

    fieldLabel: { color: palette.textSecondary, fontSize: FontSize.sm, marginTop: 6 },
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

    preview: {
      width: '100%',
      height: 220,
      borderRadius: 16,
      marginTop: 10,
      resizeMode: 'contain',
      backgroundColor: palette.backgroundElement,
    },

    pickRow: { flexDirection: 'row', gap: 10, marginTop: 6 },
    pickButton: {
      flex: 1,
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'center',
      gap: 8,
      borderColor: palette.accent,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 12,
      backgroundColor: palette.accentSoft,
    },
    pickText: { color: palette.accent, fontSize: FontSize.base, fontWeight: '700' },

    error: { color: palette.danger, fontSize: FontSize.sm },
    done: { color: palette.good, fontSize: FontSize.sm, fontWeight: '700' },

    sectionTitle: { color: palette.text, fontSize: FontSize.xl, fontWeight: '700', marginTop: 10 },
    row: {
      gap: 8,
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 14,
      paddingHorizontal: 14,
      paddingVertical: 10,
    },
    rowHead: { flexDirection: 'row', alignItems: 'center', gap: 10 },
    rowWarn: { borderColor: palette.danger },
    rowDate: { color: palette.text, fontSize: FontSize.base, fontWeight: '700' },
    rowMeta: { color: palette.textSecondary, fontSize: FontSize.xs, marginTop: 2 },
    rowWarnText: { color: palette.danger, fontSize: FontSize.xs, marginTop: 2 },
    rowSkip: { color: palette.textSecondary, fontSize: FontSize.xs },
    fates: { flexDirection: 'row', flexWrap: 'wrap', gap: 6 },
    fate: { borderRadius: 999, paddingHorizontal: 11, paddingVertical: 6, backgroundColor: palette.background },
    fateOn: { backgroundColor: palette.accent },
    fateText: { color: palette.textSecondary, fontSize: FontSize.sm },
    fateTextOn: { color: palette.accentInk, fontWeight: '700' },

    primary: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingVertical: 15,
      alignItems: 'center',
      marginTop: 14,
    },
    primaryOff: { opacity: 0.45 },
    primaryText: { color: palette.accentInk, fontSize: FontSize.base, fontWeight: '700' },
  });
