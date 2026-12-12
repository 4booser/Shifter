import { Ionicons } from '@expo/vector-icons';
import { useEffect, useState } from 'react';
import { Pressable, StyleSheet, Text, View } from 'react-native';

import { Palette, FontSize } from '@/constants/theme';
import { Brief, BriefBlock, assistant } from '@/lib/assistant';
import { todayKey } from '@/lib/calendar';
import { useEye } from '@/lib/eye';
import { t } from '@/lib/i18n';
import { briefWordsShown, maskIf } from '@/lib/mask-money';

/** The day in words, under the month where the screen used to trail off. */
export function DailyBrief({ palette, onOpen }: { palette: Palette; onOpen: () => void }) {
  const styles = makeStyles(palette);
  // The sums arrive inside the server's sentences, out of money()'s reach,
  // so «Скрыть суммы» is applied to the words here.
  const shut = useEye((state) => state.shut);
  const [brief, setBrief] = useState<Brief | null>(null);
  const [blocks, setBlocks] = useState<BriefBlock[]>([]);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    void assistant
      .brief(todayKey())
      .then(setBrief)
      .catch(() => setFailed(true));

    // The blocks are ours in full; the paragraph above them may be the
    // model's. They load apart so one being slow never hides the other.
    void assistant
      .page(todayKey())
      .then((page) => setBlocks(page.blocks))
      .catch(() => undefined);
  }, []);

  // A brief is a nicety: a server without it should show nothing rather than
  // an apology for something the reader never asked for. The blocks are our
  // own figures, and do not wait for the paragraph.
  if (brief === null && (failed || blocks.length === 0)) return null;

  return (
    <Pressable style={styles.card} onPress={onOpen}>
      {brief !== null && (
        <>
          <View style={styles.head}>
            <Text style={styles.mood}>{brief.mood ?? '💡'}</Text>
            <Text style={styles.headline} numberOfLines={2}>
              {brief.headline}
            </Text>
          </View>

          {briefWordsShown(shut, brief.source) ? (
            <>
              <Text style={styles.body}>{maskIf(shut, brief.body)}</Text>

              {brief.tip !== null && brief.tip !== '' && <Text style={styles.tip}>{maskIf(shut, brief.tip)}</Text>}
            </>
          ) : (
            <Text style={styles.body}>{t('Текст сводки скрыт вместе с суммами: модель может написать сумму в любом виде.')}</Text>
          )}
        </>
      )}

      {blocks.map((block) => (
        <View key={block.kind} style={styles.block}>
          <Text style={styles.blockTitle}>
            {block.emoji} {block.title}
          </Text>
          {block.lines.map((line, index) => (
            <View key={index} style={styles.line}>
              <Text
                style={[
                  styles.lineText,
                  line.tone === 'warn' && { color: palette.danger },
                ]}
              >
                {maskIf(shut, line.text)}
              </Text>
              {line.value !== null && (
                <Text
                  style={[
                    styles.lineValue,
                    line.tone === 'good' && { color: palette.good },
                    line.tone === 'warn' && { color: palette.danger },
                  ]}
                >
                  {maskIf(shut, line.value)}
                </Text>
              )}
            </View>
          ))}
        </View>
      ))}

      {/* Who wrote the words and what they were written from, under them every time. */}
      {brief !== null && (
        <Text style={styles.stamp}>
          {brief.source === 'model'
            ? t('Сформулировано внешней моделью Google Gemini. Ей отправлены цифры месяца: заработок, смены и часы, цель и прогресс к ней, прогноз, лучший день, доля чаевых, ближайшая выплата и время сегодняшней смены. Без названия смены и без того, кто вы. Выключается в настройках.')
            : brief.model_wording === true
              ? t('Пока написано самим Shifter. С включённой внешней моделью цифры месяца могут уйти Google Gemini, чтобы она сформулировала сводку, и тогда её слова встанут на место этих. Выключается в настройках.')
              : t('Посчитано и написано самим Shifter. Ничего из этой сводки внешним сервисам не отправлялось.')}
        </Text>
      )}

      <View style={styles.foot}>
        <Text style={styles.stamp}>
          {brief === null ? '' : brief.source === 'model' ? t('слова — от нейросети') : t('посчитал и написал сам Shifter')}
        </Text>
        <View style={styles.ask}>
          <Text style={styles.askText}>{t('Спросить')}</Text>
          <Ionicons name="chevron-forward" size={13} color={palette.accent} />
        </View>
      </View>
    </Pressable>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    card: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 18,
      padding: 16,
      gap: 8,
      marginTop: 4,
    },
    head: { flexDirection: 'row', alignItems: 'flex-start', gap: 10 },
    mood: { fontSize: FontSize['3xl'] },
    headline: { flex: 1, color: palette.text, fontSize: FontSize.lg, fontWeight: '700', lineHeight: 22 },
    body: { color: palette.text, fontSize: FontSize.md, lineHeight: 20 },
    tip: { color: palette.accent, fontSize: FontSize.md, lineHeight: 19 },
    block: {
      backgroundColor: palette.backgroundSelected,
      borderRadius: 14,
      paddingHorizontal: 12,
      paddingVertical: 10,
      gap: 5,
      marginTop: 2,
    },
    blockTitle: { color: palette.text, fontSize: FontSize.md, fontWeight: '700' },
    line: { flexDirection: 'row', alignItems: 'flex-start', gap: 10 },
    lineText: { flex: 1, color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 18 },
    lineValue: { color: palette.text, fontSize: FontSize.sm, fontWeight: '700' },
    foot: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', marginTop: 2 },
    stamp: { color: palette.textSecondary, fontSize: FontSize['2xs'] },
    ask: { flexDirection: 'row', alignItems: 'center', gap: 2 },
    askText: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '700' },
  });
