import { useRouter } from 'expo-router';
import { Ionicons } from '@expo/vector-icons';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  Image,
  Linking,
  Modal,
  RefreshControl,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  useColorScheme,
  View,
} from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Appear, Loading, Press } from '@/components/motion';
import { PendingReviewsCard } from '@/components/pending-reviews';
import { GigReport } from '@/components/gig-report';
import { Colors, Palette, FontSize } from '@/constants/theme';
import { api, ApiError } from '@/lib/api';
import { addMonths, currentMonth, dayLabel, monthBounds, todayKey } from '@/lib/calendar';
import { ShiftTemplate } from '@/lib/types';
import { addShiftToDay } from '@/lib/day-rewrite';
import { BOARD_PAGE, boardPath, Gig, payLine, photosOf, postedAgo, templateFromGig, tradeOf, withPage } from '@/lib/gigs';
import { plural, t, tf } from '@/lib/i18n';
import { buzz } from '@/lib/haptics';
import { tenth } from '../../lib/format';

type Tab = 'freelance' | 'permanent' | 'mine';

const TAB_LABEL: Record<Tab, string> = {
  freelance: 'Подработки',
  permanent: 'Постоянка',
  mine: 'Мои отклики',
};

/** The board in a pocket. */
export default function GigsScreen() {
  const router = useRouter();
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const insets = useSafeAreaInsets();

  const [tab, setTab] = useState<Tab>('freelance');
  const [board, setBoard] = useState<Gig[]>([]);
  const [replies, setReplies] = useState<Gig[]>([]);
  const [loading, setLoading] = useState(true);
  /** Null is "every trade", which is what somebody opening the board wants. */
  const [trade, setTrade] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [open, setOpen] = useState<Gig | null>(null);

  // Three months of evenings: far enough to plan, short enough to read.
  const window = useMemo(() => {
    const now = currentMonth();

    return { from: todayKey(), to: monthBounds(addMonths(now, 2)).to };
  }, []);

  /** The board comes a page at a time; a full page means the next one may have more. */
  const [more, setMore] = useState(false);

  /** The board as read with no trade picked, and whether all of it was: picking a trade narrows the board, not the
   * choice of trades. */
  const [everyTrade, setEveryTrade] = useState<{ gigs: Gig[]; whole: boolean }>({ gigs: [], whole: true });

  useEffect(() => {
    if (trade === null) setEveryTrade({ gigs: board, whole: !more });
  }, [board, more, trade]);

  /** The trades actually on the board, not the whole trade. */
  const trades = useMemo(() => {
    const counted = new Map<string, number>();

    for (const gig of everyTrade.gigs) counted.set(gig.category, (counted.get(gig.category) ?? 0) + 1);

    return [...counted.entries()]
      .sort((one, two) => two[1] - one[1])
      .map(([id, count]) => ({ id, count, ...tradeOf(id) }));
  }, [everyTrade]);

  /** A count is only worth showing when the whole board is in hand: of the first pages alone it would undercount. */
  const counted = (count: number) => (everyTrade.whole ? ` · ${count}` : '');
  const [moreBusy, setMoreBusy] = useState(false);
  /** Which reading of the board is current: a page asked for on another tab lands nowhere. */
  const reading = useRef(0);

  const load = useCallback(async () => {
    const asked = ++reading.current;

    try {
      if (tab === 'mine') {
        setReplies(await api<Gig[]>('/shifter/v1/gigs/replies'));
      } else {
        const page = await api<Gig[]>(boardPath(window.from, window.to, tab, 0, trade));

        if (asked !== reading.current) return;

        setBoard(page);
        setMore(page.length >= BOARD_PAGE);
      }

      setError(null);
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не дотянулись до сервера.'));
    } finally {
      setLoading(false);
    }
  }, [tab, trade, window.from, window.to]);

  const loadMore = async () => {
    if (tab === 'mine') return;

    const asked = reading.current;

    setMoreBusy(true);

    try {
      const page = await api<Gig[]>(boardPath(window.from, window.to, tab, board.length, trade));

      if (asked !== reading.current) return;

      setBoard((shown) => withPage(shown, page));
      setMore(page.length >= BOARD_PAGE);
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : t('Не дотянулись до сервера.'));
    } finally {
      setMoreBusy(false);
    }
  };

  useEffect(() => {
    setLoading(true);
    void load();
  }, [load]);

  const rows =
    tab === 'mine'
      ? replies
      : trade === null
        ? board
        : board.filter((gig) => gig.category === trade);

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
              void load().finally(() => setRefreshing(false));
            }}
          />
        }
      >
        <View style={styles.titleRow}>
          <Text style={styles.title}>{t('Биржа')}</Text>
          <Press accessibilityLabel={t('Мои объявления')} hitSlop={10} onPress={() => router.push('/my-listings')}>
            <Ionicons name="briefcase-outline" size={22} color={palette.textSecondary} />
          </Press>
        </View>

        <PendingReviewsCard palette={palette} />

        <View style={styles.tabs}>
          {(Object.keys(TAB_LABEL) as Tab[]).map((value) => (
            <Press
              selected={tab === value}
              key={value}
              style={[styles.tab, tab === value && styles.tabOn]}
              onPress={() => {
                // The trades are the other tab's to list.
                setTrade(null);
                setTab(value);
              }}
            >
              <Text style={[styles.tabText, tab === value && styles.tabTextOn]}>
                {t(TAB_LABEL[value])}
              </Text>
            </Press>
          ))}
        </View>

        {tab !== 'mine' && trades.length > 1 && (
          <ScrollView
            horizontal
            showsHorizontalScrollIndicator={false}
            contentContainerStyle={styles.trades}
          >
            <Press
              selected={trade === null}
              style={[styles.trade, trade === null && styles.tradeOn]}
              onPress={() => {
                buzz.choose();
                setTrade(null);
              }}
            >
              <Text style={[styles.tradeText, trade === null && styles.tradeTextOn]}>
                {t('Все')}{counted(everyTrade.gigs.length)}
              </Text>
            </Press>

            {trades.map((one) => (
              <Press
                selected={trade === one.id}
                key={one.id}
                style={[styles.trade, trade === one.id && styles.tradeOn]}
                onPress={() => {
                  buzz.choose();
                  setTrade(trade === one.id ? null : one.id);
                }}
              >
                <Text style={[styles.tradeText, trade === one.id && styles.tradeTextOn]}>
                  {one.emoji} {t(one.label)}{counted(one.count)}
                </Text>
              </Press>
            ))}
          </ScrollView>
        )}

        {error !== null && <Text style={styles.error}>{error}</Text>}
        {loading && <Loading colour={palette.backgroundElement} rows={3} height={104} />}

        {!loading && rows.length === 0 && (
          <Text style={styles.empty}>
            {tab === 'mine'
              ? t('Вы ещё никуда не откликались. Загляните в «Подработки» — там смены, которые ищут людей на вечер.')
              : tab === 'permanent'
                ? t('Постоянных мест пока нет. Заглядывайте — их выкладывают заведения города.')
                : t('На ближайшие месяцы подработок нет. Потяните вниз, чтобы обновить.')}
          </Text>
        )}

        {rows.map((gig, index) => (
          <Appear key={gig.id} index={index}>
            <GigCard gig={gig} palette={palette} onOpen={() => setOpen(gig)} />
          </Appear>
        ))}

        {tab !== 'mine' && more && !loading && (
          <Press
            accessibilityLabel={t('Показать ещё')}
            style={styles.more}
            disabled={moreBusy}
            onPress={() => void loadMore()}
          >
            <Text style={styles.moreText}>{t('Показать ещё')}</Text>
          </Press>
        )}
      </ScrollView>

      <GigSheet
        gig={open}
        palette={palette}
        onClose={() => setOpen(null)}
        onChanged={() => {
          setOpen(null);
          void load();
        }}
      />
    </>
  );
}

function GigCard({
  gig,
  palette,
  onOpen,
}: {
  gig: Gig;
  palette: Palette;
  onOpen: () => void;
}) {
  const styles = makeStyles(palette);
  const trade = tradeOf(gig.category);
  const past = gig.employment === 'freelance' && gig.date < todayKey();
  const photos = photosOf(gig);

  return (
    <Press style={[styles.card, (past || gig.status !== 'open') && styles.cardDim]} onPress={onOpen}>
      {photos.length > 0 && <Image source={{ uri: photos[0] }} style={styles.cardPhoto} />}

      <View style={styles.cardBody}>
        <View style={styles.cardHead}>
          <Text style={styles.cardEmoji}>{trade.emoji}</Text>
          <View style={styles.grow}>
            <Text style={styles.cardTitle} numberOfLines={1}>
              {gig.title}
            </Text>
            <Text style={styles.cardVenue} numberOfLines={1}>
              {gig.venue} · {gig.city}
            </Text>
          </View>
          {gig.my_response !== null && (
            <Ionicons
              name={gig.my_response.accepted ? 'checkmark-circle' : 'paper-plane'}
              size={20}
              color={gig.my_response.accepted ? palette.good : palette.accent}
            />
          )}
        </View>

        {gig.urgent && <Text style={styles.urgent}>{t('🔴 Нужен сегодня')}</Text>}

        <Text style={styles.cardPay}>{payLine(gig)}</Text>

        {/* What the rate is worth to this reader. */}
        {!gig.is_mine && gig.worth !== null && (
          <Text
            style={[
              styles.cardWorth,
              gig.worth.difference_percent > 0 && styles.better,
              gig.worth.difference_percent < 0 && styles.worse,
            ]}
          >
            {gig.worth.difference_percent === 0
              ? t('примерно ваш обычный час')
              : `${gig.worth.difference_percent > 0 ? t('выше') : t('ниже')} ${t('вашего обычного часа на')} ${Math.abs(gig.worth.difference_percent)}%`}
          </Text>
        )}

        <Text style={styles.cardMeta}>
          {gig.employment === 'freelance'
            ? `${dayLabel(gig.date)} · ${gig.start}–${gig.end}`
            : gig.schedule !== null && gig.schedule !== ''
              ? gig.schedule
              : t('постоянное место')}
          {' · '}
          {t(trade.label)}
        </Text>

        <View style={styles.cardFoot}>
          <Text style={styles.cardAge}>{postedAgo(gig.created_at)}</Text>
          {/* «★ 5,0 (1)» said nothing about what the 1 was, and painted one person's evening in the same ink as a settled… */}
          {gig.employer_rating !== null && (
            <Text
              style={[
                styles.cardRating,
                gig.employer_count < 3 && { color: palette.textSecondary },
              ]}
            >
              ★ {tenth(gig.employer_rating)} ·{' '}
              {gig.employer_count} {plural(gig.employer_count, t('отзыв'), t('отзыва'), t('отзывов'))}
            </Text>
          )}
          {gig.responses > 0 && <Text style={styles.cardAge}>{tf('откликов: {n}', { n: gig.responses })}</Text>}
        </View>
      </View>
    </Press>
  );
}

/** The whole vacancy and the one button that matters. */
function GigSheet({
  gig,
  palette,
  onClose,
  onChanged,
}: {
  gig: Gig | null;
  palette: Palette;
  onClose: () => void;
  onChanged: () => void;
}) {
  const styles = makeStyles(palette);
  const [phone, setPhone] = useState('');
  const [telegram, setTelegram] = useState('');
  const [message, setMessage] = useState('');
  // Which of the two answers. "Я выйду" is right for somebody who has
  // decided; "Пока спрошу" is for the rest, who are most of them.
  const [quiet, setQuiet] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const [photo, setPhoto] = useState(0);
  const [added, setAdded] = useState(false);

  useEffect(() => {
    setPhoto(0);
    setFailed(null);
    setAdded(false);
    // The contact fields have to go with the rest.
    setPhone('');
    setTelegram('');
    setMessage('');
    setQuiet(false);
  }, [gig]);

  if (gig === null) {
    return <Modal visible={false} transparent onRequestClose={onClose} />;
  }

  const trade = tradeOf(gig.category);
  const photos = photosOf(gig);

  const respond = async () => {
    setBusy(true);
    setFailed(null);

    try {
      await api(`/shifter/v1/gigs/${gig.id}/respond`, {
        method: 'POST',
        body: {
          message: message.trim() === '' ? null : message.trim(),
          phone: quiet || phone.trim() === '' ? null : phone.trim(),
          telegram: quiet || telegram.trim() === '' ? null : telegram.trim(),
          quiet,
        },
      });
      onChanged();
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Отклик не ушёл.'));
    } finally {
      setBusy(false);
    }
  };

  /** The other half of the handshake: the contacts, now that both said yes. */
  const open = async () => {
    setBusy(true);
    setFailed(null);

    try {
      await api(`/shifter/v1/gigs/${gig.id}/respond/open`, {
        method: 'POST',
        body: {
          message: null,
          phone: phone.trim() === '' ? null : phone.trim(),
          telegram: telegram.trim() === '' ? null : telegram.trim(),
        },
      });
      onChanged();
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не отправилось.'));
    } finally {
      setBusy(false);
    }
  };

  /** The outing, on the calendar, priced by the deal that was struck. */
  const addToCalendar = async () => {
    setBusy(true);
    setFailed(null);

    try {
      const template = await api<ShiftTemplate>('/shifter/v1/shifts', {
        method: 'POST',
        body: templateFromGig(gig),
      });

      // The day is sent whole, so whatever is already on it stays next to the
      // new shift, and one that moved meanwhile is read again rather than lost.
      await addShiftToDay(template, gig.date);

      setAdded(true);
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не добавили в календарь.'));
    } finally {
      setBusy(false);
    }
  };

  const withdraw = async () => {
    setBusy(true);

    try {
      await api(`/shifter/v1/gigs/${gig.id}/respond`, { method: 'DELETE' });
      onChanged();
    } catch (caught) {
      setFailed(caught instanceof ApiError ? caught.message : t('Не отозвали.'));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal visible animationType="slide" onRequestClose={onClose}>
      <ScrollView style={styles.screen} contentContainerStyle={styles.sheetContent}>
        <View style={styles.head}>
          <Text style={styles.sheetTitle}>{gig.title}</Text>
          <Press accessibilityLabel={t('Закрыть')} hitSlop={12} onPress={onClose}>
            <Ionicons name="close" size={26} color={palette.textSecondary} />
          </Press>
        </View>

        {photos.length > 0 && (
          <Press onPress={() => setPhoto((at) => (at + 1) % photos.length)}>
            <Image source={{ uri: photos[photo] }} style={styles.sheetPhoto} />
            {photos.length > 1 && (
              <Text style={styles.photoCount}>
                {photo + 1} / {photos.length} · {t('тапните, чтобы листать')}
              </Text>
            )}
          </Press>
        )}

        <Text style={styles.sheetVenue}>
          {trade.emoji} {gig.venue} · {gig.city}
        </Text>
        <Text style={styles.sheetPay}>{payLine(gig)}</Text>

        <Text style={styles.sheetMeta}>
          {gig.employment === 'freelance'
            ? `${dayLabel(gig.date)}, ${gig.start}–${gig.end}`
            : gig.schedule !== null && gig.schedule !== ''
              ? gig.schedule
              : t('постоянное место')}
          {' · '}
          {t(trade.label)}
          {gig.slots > 1 ? ` · ${t('мест')}: ${gig.slots}` : ''}
        </Text>
        <Text style={styles.sheetPosted}>{tf('Опубликовано {when}', { when: postedAgo(gig.created_at) })}</Text>

        {gig.details !== null && gig.details !== '' && (
          <Text style={styles.sheetDetails}>{gig.details}</Text>
        )}

        {gig.is_mine ? (
          <Text style={styles.sheetNote}>{t('Это ваша вакансия. Отклики видно на сайте.')}</Text>
        ) : gig.my_response !== null ? (
          <>
            <Text style={styles.sheetNote}>
              {
                {
                  quiet: t('Вы спросили про смену. Контакты пока при вас — заведение видит только вашу карточку и звёзды.'),
                  direct: t('Отклик отправлен. Заведение видит ваши контакты.'),
                  invited: t('Вас зовут! Осталось открыть контакты — тогда смогут позвонить.'),
                  open: t('Вас взяли. Заведение получило ваши контакты.'),
                }[gig.my_response.stage]
              }
            </Text>

            {gig.my_response.stage === 'invited' && (
              <>
                <Text style={styles.fieldLabel}>{t('Телефон')}</Text>
                <TextInput
                  style={styles.input}
                  value={phone}
                  onChangeText={setPhone}
                  keyboardType="phone-pad"
                  placeholder="+380…"
                  placeholderTextColor={palette.textSecondary}
                />

                <Text style={styles.fieldLabel}>{t('Телеграм')}</Text>
                <TextInput
                  style={styles.input}
                  value={telegram}
                  onChangeText={setTelegram}
                  autoCapitalize="none"
                  placeholder={t("@ник")}
                  placeholderTextColor={palette.textSecondary}
                />

                <Press
                  style={[styles.primary, busy && { opacity: 0.6 }]}
                  disabled={busy}
                  onPress={() => void open()}
                >
                  <Text style={styles.primaryText}>
                    {busy ? t('Отправляем…') : t('Открыть контакты')}
                  </Text>
                </Press>
              </>
            )}

            {gig.my_response.accepted && gig.employment === 'freelance' && (
              <Press
                style={[styles.primary, (busy || added) && { opacity: 0.6 }]}
                disabled={busy || added}
                onPress={() => void addToCalendar()}
              >
                <Text style={styles.primaryText}>
                  {added
                    ? t('Смена в календаре')
                    : busy
                      ? t('Добавляем…')
                      : `${t('Добавить в календарь')} · ${payLine(gig)}`}
                </Text>
              </Press>
            )}

            {failed !== null && <Text style={styles.error}>{failed}</Text>}
            {!gig.my_response.accepted && (
              <Press style={styles.ghost} disabled={busy} onPress={() => void withdraw()}>
                <Text style={styles.ghostText}>{t('Отозвать отклик')}</Text>
              </Press>
            )}
          </>
        ) : (
          <>
            <View style={styles.answers}>
              <Press
                selected={!quiet}
                style={[styles.answer, !quiet && styles.answerOn]}
                onPress={() => setQuiet(false)}
              >
                <Text style={[styles.answerText, !quiet && styles.answerTextOn]}>
                  {t('Я выйду')}
                </Text>
              </Press>
              <Press
                selected={quiet}
                style={[styles.answer, quiet && styles.answerOn]}
                onPress={() => setQuiet(true)}
              >
                <Text style={[styles.answerText, quiet && styles.answerTextOn]}>
                  {t('Пока спрошу')}
                </Text>
              </Press>
            </View>

            {!quiet && (
              <>
                <Text style={styles.fieldLabel}>{t('Телефон')}</Text>
                <TextInput
                  style={styles.input}
                  value={phone}
                  onChangeText={setPhone}
                  keyboardType="phone-pad"
                  placeholder="+380…"
                  placeholderTextColor={palette.textSecondary}
                />

                <Text style={styles.fieldLabel}>{t('Телеграм')}</Text>
                <TextInput
                  style={styles.input}
                  value={telegram}
                  onChangeText={setTelegram}
                  autoCapitalize="none"
                  placeholder={t("@ник")}
                  placeholderTextColor={palette.textSecondary}
                />
              </>
            )}

            <Text style={styles.fieldLabel}>{t('Пара слов о себе')}</Text>
            <TextInput
              style={[styles.input, styles.inputTall]}
              value={message}
              onChangeText={setMessage}
              multiline
              placeholder={t("Опыт, когда свободны")}
              placeholderTextColor={palette.textSecondary}
            />

            {failed !== null && <Text style={styles.error}>{failed}</Text>}

            <Press
              style={[styles.primary, busy && { opacity: 0.6 }]}
              disabled={busy}
              onPress={() => void respond()}
            >
              <Text style={styles.primaryText}>
                {busy ? t('Отправляем…') : quiet ? t('Спросить') : t('Я выйду')}
              </Text>
            </Press>

            <Text style={styles.privacy}>
              {quiet
                ? t('Заведение увидит вашу карточку и звёзды. Телефон откроете сами, когда договоритесь.')
                : t('Контакты уйдут только этому заведению — на доске их не видно.')}
            </Text>
          </>
        )}

        {/* The venue's own side of the exchange. */}
        {gig.my_response?.venue_phone !== null &&
          gig.my_response?.venue_phone !== undefined && (
            <Press
              style={styles.ghost}
              onPress={() => void Linking.openURL(`tel:${gig.my_response!.venue_phone!}`)}
            >
              <Text style={styles.ghostText}>
                {t('Позвонить в заведение')} · {gig.my_response.venue_phone}
              </Text>
            </Press>
          )}

        {gig.my_response?.venue_telegram !== null &&
          gig.my_response?.venue_telegram !== undefined && (
            <Press
              style={styles.ghost}
              onPress={() =>
                void Linking.openURL(
                  `https://t.me/${gig.my_response!.venue_telegram!.replace(/^@/, '')}`,
                )
              }
            >
              <Text style={styles.ghostText}>
                {t('Написать в телеграм')} · {gig.my_response.venue_telegram}
              </Text>
            </Press>
          )}

        {/* Hiding the poster closes the sheet and reloads the board, which no longer has them on it. */}
        {!gig.is_mine && <GigReport gigId={gig.id} palette={palette} onHidden={onChanged} />}
      </ScrollView>
    </Modal>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    screen: { flex: 1, backgroundColor: palette.background },
    content: { padding: 14, paddingBottom: 48, gap: 12 },
    sheetContent: { padding: 20, paddingTop: 64, paddingBottom: 48, gap: 8 },
    title: { color: palette.text, fontSize: FontSize['4xl'], fontWeight: '800' },
    titleRow: { flexDirection: 'row', justifyContent: 'space-between', alignItems: 'center' },
    grow: { flex: 1 },
    error: { color: palette.danger, fontSize: FontSize.sm },
    // Two answers, side by side, so the quiet one is a choice rather than a
    // link somebody has to find under the button they were about to press.
    answers: { flexDirection: 'row', gap: 8, marginTop: 4 },
    answer: {
      flex: 1,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 14,
      paddingVertical: 11,
      alignItems: 'center',
    },
    answerOn: { borderColor: palette.accent, backgroundColor: palette.accentSoft },
    answerText: { color: palette.textSecondary, fontSize: FontSize.md, fontWeight: '600' },
    answerTextOn: { color: palette.accent, fontWeight: '800' },
    trades: { gap: 6, paddingRight: 14 },
    trade: {
      borderWidth: 1,
      borderColor: palette.border,
      backgroundColor: palette.backgroundElement,
      borderRadius: 999,
      paddingHorizontal: 12,
      paddingVertical: 7,
    },
    tradeOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    tradeText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '700' },
    tradeTextOn: { color: palette.accentInk },
    empty: { color: palette.textSecondary, fontSize: FontSize.md, lineHeight: 20, marginTop: 12 },

    tabs: { flexDirection: 'row', gap: 8 },
    tab: {
      flex: 1,
      alignItems: 'center',
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 9,
    },
    tabOn: { backgroundColor: palette.accent, borderColor: palette.accent },
    tabText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600' },
    tabTextOn: { color: palette.accentInk },

    more: {
      alignSelf: 'center',
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingHorizontal: 18,
      paddingVertical: 9,
    },
    moreText: { color: palette.text, fontSize: FontSize.sm, fontWeight: '600' },

    card: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 18,
      overflow: 'hidden',
    },
    cardDim: { opacity: 0.55 },
    cardPhoto: { width: '100%', height: 130, backgroundColor: palette.backgroundSelected },
    cardBody: { padding: 14, gap: 5 },
    cardHead: { flexDirection: 'row', alignItems: 'center', gap: 10 },
    cardEmoji: { fontSize: FontSize['3xl'] },
    cardTitle: { color: palette.text, fontSize: FontSize.lg, fontWeight: '700' },
    cardVenue: { color: palette.textSecondary, fontSize: FontSize.sm, marginTop: 1 },
    cardPay: { color: palette.accent, fontSize: FontSize.xl, fontWeight: '800' },
    urgent: { color: palette.danger, fontSize: FontSize.sm, fontWeight: '800' },
    cardWorth: { color: palette.textSecondary, fontSize: FontSize.sm, fontWeight: '600' },
    better: { color: palette.good },
    worse: { color: palette.danger },
    cardMeta: { color: palette.text, fontSize: FontSize.sm },
    cardFoot: { flexDirection: 'row', alignItems: 'center', gap: 12, marginTop: 2 },
    cardAge: { color: palette.textSecondary, fontSize: FontSize.xs },
    cardRating: { color: palette.good, fontSize: FontSize.xs, fontWeight: '600' },

    head: { flexDirection: 'row', alignItems: 'flex-start', gap: 12 },
    sheetTitle: { flex: 1, color: palette.text, fontSize: FontSize['3xl'], fontWeight: '800' },
    sheetPhoto: {
      width: '100%',
      height: 220,
      borderRadius: 16,
      marginTop: 10,
      backgroundColor: palette.backgroundElement,
    },
    photoCount: { color: palette.textSecondary, fontSize: FontSize.xs, textAlign: 'center', marginTop: 6 },
    sheetVenue: { color: palette.text, fontSize: FontSize.lg, fontWeight: '600', marginTop: 10 },
    sheetPay: { color: palette.accent, fontSize: FontSize['3xl'], fontWeight: '800' },
    sheetMeta: { color: palette.text, fontSize: FontSize.md },
    sheetPosted: { color: palette.textSecondary, fontSize: FontSize.xs },
    sheetDetails: { color: palette.text, fontSize: FontSize.md, lineHeight: 21, marginTop: 8 },
    sheetNote: { color: palette.textSecondary, fontSize: FontSize.md, lineHeight: 20, marginTop: 12 },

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
    inputTall: { minHeight: 90, textAlignVertical: 'top' },

    primary: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingVertical: 15,
      alignItems: 'center',
      marginTop: 16,
    },
    primaryText: { color: palette.accentInk, fontSize: FontSize.lg, fontWeight: '700' },
    privacy: { color: palette.textSecondary, fontSize: FontSize.xs, textAlign: 'center', marginTop: 8 },

    ghost: {
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 13,
      alignItems: 'center',
      marginTop: 14,
    },
    ghostText: { color: palette.text, fontSize: FontSize.base, fontWeight: '600' },
  });
