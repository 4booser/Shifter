import { Ionicons } from '@expo/vector-icons';
import { useFocusEffect, useRouter } from 'expo-router';
import { useCallback, useEffect, useRef, useState } from 'react';
import {
  ActivityIndicator,
  KeyboardAvoidingView,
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
import { Colors, Palette, FontSize } from '@/constants/theme';
import { ApiError } from '@/lib/api';
import { AssistantGap, AssistantMessage, AssistantReport, assistant } from '@/lib/assistant';
import { Consents, consents } from '@/lib/consents';
import { currentMonth, monthBounds, monthLabel, todayKey } from '@/lib/calendar';
import { t, tf } from '@/lib/i18n';

type Tab = 'chat' | 'gaps' | 'report';

const TAB_LABEL: Record<Tab, string> = {
  chat: 'Вопросы',
  gaps: 'Пробелы',
  report: 'Месяц',
};

/** What people actually want to know, offered before they have to phrase it. */
const OPENERS = [
  'Сколько я заработал в этом месяце?',
  'Сколько стоит мой час?',
  'Когда придут деньги?',
  'Какой был лучший день?',
  'Сколько принесли чаевые?',
];

/** The assistant in the pocket. */
export default function AssistantScreen() {
  const router = useRouter();
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const insets = useSafeAreaInsets();

  const [tab, setTab] = useState<Tab>('chat');
  const [thread, setThread] = useState<AssistantMessage[]>([]);
  const [gaps, setGaps] = useState<AssistantGap[]>([]);
  const [report, setReport] = useState<AssistantReport | null>(null);
  const [draft, setDraft] = useState('');
  const [busy, setBusy] = useState(false);
  const [writing, setWriting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [outside, setOutside] = useState<Consents | null>(null);

  const scroller = useRef<ScrollView>(null);

  useEffect(() => {
    void assistant.messages().then(setThread).catch(() => undefined);
    void assistant.gaps(todayKey()).then(setGaps).catch(() => undefined);
  }, []);

  // Focus, not mount: the switch lives in Settings, and coming back from it
  // must not leave the note saying what is no longer so.
  useFocusEffect(
    useCallback(() => {
      void consents.get().then(setOutside).catch(() => undefined);
    }, []),
  );

  const ask = useCallback(
    async (text: string) => {
      const question = text.trim();

      if (question === '' || busy) return;

      setBusy(true);
      setError(null);
      setDraft('');

      // Your own words appear at once: waiting for a round trip to see them
      // typed back is what makes a chat feel broken.
      const mine: AssistantMessage = {
        id: -Date.now(),
        role: 'user',
        text: question,
        source: null,
        created_at: new Date().toISOString(),
      };

      setThread((current) => [...current, mine]);

      try {
        const bounds = monthBounds(currentMonth());
        const answer = await assistant.ask(question, bounds.from, bounds.to, todayKey());

        setThread((current) => [...current, answer]);
      } catch (caught) {
        setError(caught instanceof ApiError ? caught.message : t('Ответ не пришёл.'));
        setThread((current) => current.filter((message) => message.id !== mine.id));
        setDraft(question);
      } finally {
        setBusy(false);
      }
    },
    [busy],
  );

  const makeReport = async () => {
    setWriting(true);
    setError(null);

    try {
      const bounds = monthBounds(currentMonth());

      setReport(await assistant.report(bounds.from, bounds.to));
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Разбор не собрался.'));
    } finally {
      setWriting(false);
    }
  };

  return (
    <KeyboardAvoidingView
      style={styles.screen}
      behavior={Platform.OS === 'ios' ? 'padding' : undefined}
    >
      <View style={[styles.head, { paddingTop: insets.top + 12 }]}>
        <Text style={styles.title}>{t('Помощник')}</Text>
        <Press accessibilityLabel={t('Закрыть')} hitSlop={12} onPress={() => router.back()}>
          <Ionicons name="close" size={26} color={palette.textSecondary} />
        </Press>
      </View>

      <View style={styles.tabs}>
        {(Object.keys(TAB_LABEL) as Tab[]).map((value) => (
          <Press
            selected={tab === value}
            key={value}
            style={[styles.tab, tab === value && styles.tabOn]}
            onPress={() => setTab(value)}
          >
            <Text style={[styles.tabText, tab === value && styles.tabTextOn]}>
              {t(TAB_LABEL[value])}
              {value === 'gaps' && gaps.length > 0 ? ` · ${gaps.length}` : ''}
            </Text>
          </Press>
        ))}
      </View>

      <ScrollView
        ref={scroller}
        style={styles.body}
        contentContainerStyle={styles.bodyInner}
        onContentSizeChange={() => {
          if (tab === 'chat') scroller.current?.scrollToEnd({ animated: true });
        }}
      >
        {error !== null && <Text style={styles.error}>{error}</Text>}

        {tab === 'chat' && (
          <>
            {thread.length === 0 && (
              <Text style={styles.lead}>{t('Всё, чем он отвечает, посчитано по вашим сменам — цифры он не выдумывает.')}</Text>
            )}

            {/* Who words the answers and what goes to them, said where the
                question is typed: the question goes out exactly as written. */}
            {outside !== null && (
              <Text style={styles.stamp}>
                {outside.model_wording && outside.model_available
                  ? t('Ответы и разборы формулирует внешняя модель Google Gemini. Ей уходит ваш вопрос дословно, поэтому не пишите в нём того, что не сказали бы постороннему, и цифры периода: заработок, чистыми, налог, удержания, tip-out, часы и заработок по местам, прошлый период и ожидаемая выплата. Места уходят под метками, без названий. Выключается в настройках.')
                  : t('Ответы считает и пишет сам Shifter. Ни вопросы, ни цифры внешним сервисам не отправляются.')}
              </Text>
            )}

            {thread.map((message) => (
              <View
                key={message.id}
                style={[styles.bubble, message.role === 'user' ? styles.mine : styles.theirs]}
              >
                <Text style={message.role === 'user' ? styles.mineText : styles.theirsText}>
                  {message.text}
                </Text>
                {message.role === 'assistant' && (
                  <Text style={styles.stamp}>
                    {message.source === 'model'
                      ? t('слова — от нейросети')
                      : t('посчитал и написал сам Shifter')}
                  </Text>
                )}
              </View>
            ))}

            {busy && <ActivityIndicator color={palette.accent} style={{ alignSelf: 'flex-start' }} />}

            {thread.length === 0 && (
              <View style={styles.openers}>
                {OPENERS.map((opener) => (
                  <Press key={opener} style={styles.opener} onPress={() => void ask(opener)}>
                    <Text style={styles.openerText}>{t(opener)}</Text>
                  </Press>
                ))}
              </View>
            )}
          </>
        )}

        {tab === 'gaps' && (
          <GapList
            gaps={gaps}
            palette={palette}
            onAnswered={(id) => setGaps((current) => current.filter((gap) => gap.id !== id))}
          />
        )}

        {tab === 'report' && (
          <>
            <Text style={styles.lead}>
              {tf(
                'Соберём {month} в короткий разбор: откуда деньги, лучший день, как этот месяц сидит против прошлого.',
                { month: monthLabel(currentMonth()).toLowerCase() },
              )}
            </Text>

            <Press
              style={[styles.primary, writing && { opacity: 0.6 }]}
              disabled={writing}
              onPress={() => void makeReport()}
            >
              <Text style={styles.primaryText}>{writing ? t('Пишем…') : t('Разобрать месяц')}</Text>
            </Press>

            {report !== null && (
              <View style={styles.reportCard}>
                <Text style={styles.reportSummary}>{report.summary}</Text>

                <View style={styles.statGrid}>
                  {report.stats.map((stat) => (
                    <View key={stat.label} style={styles.stat}>
                      <Text style={styles.statLabel}>{stat.label}</Text>
                      <Text style={styles.statValue}>{stat.value}</Text>
                    </View>
                  ))}
                </View>

                {report.paragraphs.map((paragraph, index) => (
                  <Text key={index} style={styles.paragraph}>
                    {paragraph}
                  </Text>
                ))}

                <Text style={styles.stamp}>
                  {report.source === 'model'
                    ? t('слова — от нейросети')
                    : t('посчитал и написал сам Shifter')}
                </Text>
              </View>
            )}
          </>
        )}
      </ScrollView>

      {tab === 'chat' && (
        <View style={[styles.composer, { paddingBottom: Math.max(insets.bottom, 12) }]}>
          <TextInput
            style={styles.input}
            value={draft}
            onChangeText={setDraft}
            maxLength={500}
            placeholder={t("Спросите про месяц, день, час…")}
            placeholderTextColor={palette.textSecondary}
            onSubmitEditing={() => void ask(draft)}
            returnKeyType="send"
          />
          <Press
            accessibilityLabel={t('Отправить')}
            style={[styles.send, (busy || draft.trim() === '') && { opacity: 0.4 }]}
            disabled={busy || draft.trim() === ''}
            onPress={() => void ask(draft)}
          >
            <Ionicons name="arrow-up" size={20} color={palette.accentInk} />
          </Press>
        </View>
      )}
    </KeyboardAvoidingView>
  );
}

/** The blanks, one card each. */
function GapList({
  gaps,
  palette,
  onAnswered,
}: {
  gaps: AssistantGap[];
  palette: Palette;
  onAnswered: (id: string) => void;
}) {
  const styles = makeStyles(palette);
  const [values, setValues] = useState<Record<string, string>>({});
  const [saving, setSaving] = useState<string | null>(null);

  if (gaps.length === 0) {
    return <Text style={styles.lead}>{t('Пробелов нет — всё, что было, вы уже отметили.')}</Text>;
  }

  const answer = async (gap: AssistantGap) => {
    const raw = values[gap.id];

    if (raw === undefined || raw.trim() === '') return;

    setSaving(gap.id);

    try {
      await assistant.answerGap(gap.kind, gap.date, gap.shift_id, Number(raw) || 0);
      onAnswered(gap.id);
    } finally {
      setSaving(null);
    }
  };

  return (
    <>
      <Text style={styles.lead}>{t('Каждый ответ ложится прямо в тот день и делает все итоги честнее.')}</Text>

      {gaps.map((gap) => (
        <View key={gap.id} style={styles.gapCard}>
          <Text style={styles.gapQuestion}>{gap.question}</Text>
          <View style={styles.gapRow}>
            <TextInput
              style={[styles.input, styles.gapInput]}
              keyboardType="numeric"
              placeholder="0"
              placeholderTextColor={palette.textSecondary}
              value={values[gap.id] ?? ''}
              onChangeText={(value) => setValues((current) => ({ ...current, [gap.id]: value }))}
            />
            <Press
              style={[styles.gapSave, saving === gap.id && { opacity: 0.6 }]}
              disabled={saving === gap.id}
              onPress={() => void answer(gap)}
            >
              <Text style={styles.gapSaveText}>{t('Записать')}</Text>
            </Press>
          </View>
        </View>
      ))}
    </>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    head: {
      flexDirection: 'row',
      alignItems: 'center',
      justifyContent: 'space-between',
      paddingHorizontal: 20,
      paddingBottom: 8,
    },
    title: { color: palette.text, fontSize: FontSize['3xl'], fontWeight: '800' },

    tabs: { flexDirection: 'row', gap: 8, paddingHorizontal: 20, paddingBottom: 10 },
    tab: {
      flex: 1,
      alignItems: 'center',
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 8,
    },
    tabOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    tabText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600' },
    tabTextOn: { color: palette.accentInk },

    body: { flex: 1 },
    bodyInner: { padding: 20, paddingTop: 4, paddingBottom: 28, gap: 10 },
    lead: { color: palette.textSecondary, fontSize: FontSize.md, lineHeight: 20 },
    error: { color: palette.danger, fontSize: FontSize.sm },

    bubble: { maxWidth: '88%', borderRadius: 16, paddingHorizontal: 14, paddingVertical: 10 },
    mine: { alignSelf: 'flex-end', backgroundColor: palette.accent },
    mineText: { color: palette.accentInk, fontSize: FontSize.base, lineHeight: 21 },
    theirs: {
      alignSelf: 'flex-start',
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
    },
    theirsText: { color: palette.text, fontSize: FontSize.base, lineHeight: 21 },
    stamp: { color: palette.textSecondary, fontSize: FontSize['2xs'], marginTop: 5 },

    openers: { gap: 8, marginTop: 8 },
    opener: {
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 14,
      paddingVertical: 10,
    },
    openerText: { color: palette.text, fontSize: FontSize.md },

    composer: {
      flexDirection: 'row',
      alignItems: 'center',
      gap: 10,
      paddingHorizontal: 20,
      paddingTop: 10,
      borderTopColor: palette.border,
      borderTopWidth: 1,
      backgroundColor: palette.background,
    },
    input: {
      flex: 1,
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 22,
      paddingHorizontal: 16,
      paddingVertical: 11,
      color: palette.text,
      fontSize: FontSize.base,
    },
    send: {
      width: 42,
      height: 42,
      borderRadius: 21,
      backgroundColor: palette.accent,
      alignItems: 'center',
      justifyContent: 'center',
    },

    gapCard: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 16,
      padding: 14,
      gap: 10,
    },
    gapQuestion: { color: palette.text, fontSize: FontSize.base, lineHeight: 20 },
    gapRow: { flexDirection: 'row', alignItems: 'center', gap: 10 },
    gapInput: { borderRadius: 12 },
    gapSave: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingHorizontal: 16,
      paddingVertical: 11,
    },
    gapSaveText: { color: palette.accentInk, fontSize: FontSize.sm, fontWeight: '700' },

    primary: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingVertical: 14,
      alignItems: 'center',
      marginTop: 4,
    },
    primaryText: { color: palette.accentInk, fontSize: FontSize.base, fontWeight: '700' },

    reportCard: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 18,
      padding: 16,
      gap: 10,
      marginTop: 6,
    },
    reportSummary: { color: palette.text, fontSize: FontSize.lg, fontWeight: '700', lineHeight: 22 },
    statGrid: { flexDirection: 'row', flexWrap: 'wrap', gap: 8 },
    stat: {
      minWidth: '46%',
      flexGrow: 1,
      backgroundColor: palette.backgroundSelected,
      borderRadius: 12,
      paddingHorizontal: 12,
      paddingVertical: 9,
    },
    statLabel: { color: palette.textSecondary, fontSize: FontSize['2xs'] },
    statValue: { color: palette.text, fontSize: FontSize.lg, fontWeight: '800', marginTop: 2 },
    paragraph: { color: palette.text, fontSize: FontSize.md, lineHeight: 21 },
  });
