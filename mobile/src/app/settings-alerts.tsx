import { Ionicons } from '@expo/vector-icons';
import { useRouter } from 'expo-router';
import { useEffect, useState } from 'react';
import {
  ActivityIndicator,
  Linking,
  ScrollView,
  StyleSheet,
  Switch,
  Text,
  useColorScheme,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Press } from '@/components/motion';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { api } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import { t, useLang } from '@/lib/i18n';
import { DeviceSettings, deviceSettings, PushState, registerForPush, usePush } from '@/lib/notifications';

type Profile = Pick<Wire.ProfileDto, 'email' | 'monthly_letter'>;

/** One switch row: title, hint, and the switch itself. */
function NudgeRow(props: {
  title: string;
  hint: string;
  value: boolean;
  onFlip: (value: boolean) => void;
  palette: Palette;
  styles: ReturnType<typeof makeStyles>;
}) {
  return (
    <View style={props.styles.row}>
      <View style={props.styles.grow}>
        <Text style={props.styles.rowTitle}>{props.title}</Text>
        <Text style={props.styles.rowHint}>{props.hint}</Text>
      </View>
      <Switch
        value={props.value}
        onValueChange={props.onFlip}
        trackColor={{ true: props.palette.accent, false: props.palette.border }}
      />
    </View>
  );
}

/** What the screen says in place of the switches, for each way registering can stop short; null when there are switches to show. */
function pushNotice(push: PushState): { text: string; retry: boolean; settings: boolean } | null {
  switch (push.kind) {
    case 'simulator':
      return {
        text: t('Пуш-служба на этом устройстве не зарегистрирована — переключатели появятся на настоящем телефоне.'),
        retry: false,
        settings: false,
      };
    case 'unconfigured':
      return {
        text: t('Уведомления в этой версии приложения ещё не настроены. Они заработают после обновления.'),
        retry: false,
        settings: false,
      };
    case 'denied':
      return {
        text: t('Уведомления для Shifter выключены в настройках телефона.'),
        retry: true,
        settings: true,
      };
    case 'failed':
      return {
        text:
          push.reason === 'offline'
            ? t('Пуши не подключены: нет связи с сервером.')
            : `${t('Пуши не подключены.')} ${t('Причина')}: ${push.reason}`,
        retry: true,
        settings: false,
      };
    default:
      return null;
  }
}

/** Everything that arrives on its own: the three pushes and the month's letter. */
export default function SettingsAlertsScreen() {
  const router = useRouter();
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const insets = useSafeAreaInsets();

  const push = usePush((state) => state.push);
  const token = push.kind === 'registered' ? push.token : null;
  const notice = pushNotice(push);
  const [nudges, setNudges] = useState<DeviceSettings | null>(null);
  const [profile, setProfile] = useState<Profile | null>(null);
  const [letter, setLetter] = useState(false);

  useEffect(() => {
    if (token !== null) void deviceSettings(token).then(setNudges);

    void api<Profile>('/shifter/v1/account')
      .then((loaded) => {
        setProfile(loaded);
        setLetter(loaded.monthly_letter);
      })
      .catch(() => setProfile(null));
  }, [token]);

  const flip = (patch: Partial<DeviceSettings>) => {
    if (token === null || nudges === null) return;

    setNudges({ ...nudges, ...patch });
    void deviceSettings(token, patch).then((fresh) => fresh !== null && setNudges(fresh));
  };

  return (
    <ScrollView
      style={styles.screen}
      contentContainerStyle={[styles.content, { paddingTop: insets.top + 12 }]}
    >
      <View style={styles.head}>
        <Text style={styles.title}>{t('Уведомления')}</Text>
        <Press accessibilityLabel={t('Закрыть')} hitSlop={12} onPress={() => router.back()}>
          <Ionicons name="close" size={26} color={palette.textSecondary} />
        </Press>
      </View>

      {notice !== null ? (
        <View style={styles.card}>
          <Text style={styles.lead}>{notice.text}</Text>
          {notice.settings && (
            <Press style={styles.linkRow} onPress={() => void Linking.openSettings()}>
              <Ionicons name="settings-outline" size={20} color={palette.textSecondary} />
              <Text style={styles.linkText}>{t('Открыть настройки телефона')}</Text>
            </Press>
          )}
          {notice.retry && (
            <Press style={styles.linkRow} onPress={() => void registerForPush(useLang.getState().lang)}>
              <Ionicons name="refresh" size={20} color={palette.accent} />
              <Text style={styles.linkText}>{t('Повторить')}</Text>
            </Press>
          )}
        </View>
      ) : token === null || nudges === null ? (
        <ActivityIndicator color={palette.accent} />
      ) : (
        <View style={styles.card}>
          <NudgeRow
            title={t('Завтра смена')}
            hint={`${t('Вечером накануне, в')} ${nudges.notify_at}`}
            value={nudges.notify_tomorrow}
            onFlip={(value) => flip({ notify_tomorrow: value })}
            palette={palette}
            styles={styles}
          />
          <NudgeRow
            title={t('Сегодня зарплата')}
            hint={t('Утром того дня, когда деньги должны прийти.')}
            value={nudges.notify_payday}
            onFlip={(value) => flip({ notify_payday: value })}
            palette={palette}
            styles={styles}
          />
          <NudgeRow
            title={t('Вчера не закрыт')}
            hint={t('Вечером, если смена записана, а чаевых и продаж нет.')}
            value={nudges.notify_unclosed}
            onFlip={(value) => flip({ notify_unclosed: value })}
            palette={palette}
            styles={styles}
          />
        </View>
      )}

      <Text style={styles.section}>{t('Письмо месяца')}</Text>
      {profile === null || profile.email === null ? (
        <Text style={styles.lead}>
          {t('Почтового адреса ещё нет. Впишите его в «Аккаунт и ключи» — и итог месяца можно получать письмом.')}
        </Text>
      ) : (
        <Press
          style={styles.linkRow}
          onPress={() => {
            const next = !letter;

            // Optimistic and honest about failure: flipped back if the
            // server refuses, never left claiming what did not happen.
            setLetter(next);

            void api('/shifter/v1/account/avatar/letter', {
              method: 'PUT',
              body: { on: next },
            }).catch(() => setLetter(!next));
          }}
        >
          <Ionicons
            name={letter ? 'mail' : 'mail-outline'}
            size={20}
            color={letter ? palette.accent : palette.textSecondary}
          />
          <View style={styles.grow}>
            <Text style={styles.linkText}>
              {letter ? t('Присылать на') : t('Итог месяца письмом')}
              {letter ? ` ${profile.email}` : ''}
            </Text>
            <Text style={styles.rowHint}>
              {t('Раз в месяц, когда цифры окончательные. В каждом письме — ссылка, которая их прекращает.')}
            </Text>
          </View>
          <Ionicons
            name={letter ? 'checkmark-circle' : 'ellipse-outline'}
            size={20}
            color={letter ? palette.good : palette.textSecondary}
          />
        </Press>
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
    grow: { flex: 1 },

    card: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 16,
      padding: 16,
      gap: 14,
    },
    section: { color: palette.text, fontSize: FontSize.lg, fontWeight: '700', marginTop: 10 },
    row: { flexDirection: 'row', alignItems: 'center', gap: 12 },
    rowTitle: { color: palette.text, fontSize: FontSize.base, fontWeight: '600' },
    rowHint: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 18, marginTop: 3 },
    lead: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 18 },

    linkRow: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 10,
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 14,
      paddingHorizontal: 14,
      paddingVertical: 13,
    },
    linkText: { color: palette.text, fontSize: FontSize.md, flex: 1 },
  });
