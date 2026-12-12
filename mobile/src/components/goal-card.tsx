import { useEffect, useState } from 'react';
import { ActivityIndicator, StyleSheet, Text, TextInput, View } from 'react-native';

import { Press } from '@/components/motion';
import { buzz } from '@/lib/haptics';
import { Palette, FontSize } from '@/constants/theme';
import { api } from '@/lib/api';
import { t } from '@/lib/i18n';
import { Goal, monthGoal } from '@/lib/goals';
import { money } from '@/lib/types';

/** The month's goal, finally on the phone — the site had the meter for a season while the pocket could only look… */
export function GoalCard({
  palette,
  earned,
  visible,
  from,
  to,
}: {
  palette: Palette;
  earned: number;
  /** Only the month span gets the meter, like the site. */
  visible: boolean;
  /** The month on screen. */
  from: string;
  to: string;
}) {
  const styles = makeStyles(palette);
  const [rows, setRows] = useState<Goal[] | undefined>(undefined);
  const [editing, setEditing] = useState(false);
  const [draft, setDraft] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    void api<Goal[]>('/shifter/v1/goals')
      .then(setRows)
      .catch(() => setRows([]));
  }, []);

  if (!visible || rows === undefined) return null;

  const goal = monthGoal(rows, from, to);

  const save = async () => {
    const amount = Number(draft.replace(',', '.'));

    if (!Number.isFinite(amount) || amount <= 0) return;

    setBusy(true);

    try {
      // A pinned goal is edited where it is pinned; the standing one, or a
      // first goal, stays standing.
      const saved = await api<Goal>('/shifter/v1/goals', {
        method: 'PUT',
        body: { period: 'month', amount, anchor: goal?.anchor ?? null, note: null },
      });

      setRows([...rows.filter((row) => row.id !== saved.id), saved]);
      setEditing(false);
      buzz.won();
    } catch {
      buzz.lost();
    } finally {
      setBusy(false);
    }
  };

  const clear = async () => {
    if (goal === null) return;

    setBusy(true);

    try {
      await api<void>(`/shifter/v1/goals/${goal.id}`, { method: 'DELETE' });
      setRows(rows.filter((row) => row.id !== goal.id));
      setEditing(false);
      buzz.commit();
    } catch {
      buzz.lost();
    } finally {
      setBusy(false);
    }
  };

  const share = goal === null || goal.amount <= 0 ? 0 : Math.min(1, earned / goal.amount);
  const left = goal === null ? 0 : Math.max(0, goal.amount - earned);

  return (
    <View style={styles.card}>
      <View style={styles.headRow}>
        <Text style={styles.cardTitle}>{t('Цель месяца')}</Text>
        {goal !== null && !editing && (
          <Press hitSlop={8} onPress={() => { setDraft(String(goal.amount)); setEditing(true); }}>
            <Text style={styles.editLink}>{t('Изменить')}</Text>
          </Press>
        )}
      </View>

      {goal === null && !editing && (
        <Press style={styles.invite} onPress={() => { setDraft(''); setEditing(true); }}>
          <Text style={styles.inviteText}>
            {t('Задайте сумму — и месяц будет заполнять эту шкалу.')}
          </Text>
        </Press>
      )}

      {editing && (
        <View style={styles.editRow}>
          <TextInput
            style={styles.input}
            value={draft}
            onChangeText={setDraft}
            keyboardType="decimal-pad"
            placeholder="60000"
            placeholderTextColor={palette.textSecondary}
            autoFocus
          />
          <Press style={styles.save} disabled={busy} onPress={() => void save()}>
            {busy ? <ActivityIndicator color={palette.accentInk} size="small" /> : <Text style={styles.saveText}>{t('Сохранить')}</Text>}
          </Press>
          {goal !== null && (
            <Press hitSlop={8} disabled={busy} onPress={() => void clear()}>
              <Text style={styles.clearLink}>{t('Убрать')}</Text>
            </Press>
          )}
        </View>
      )}

      {goal !== null && !editing && (
        <>
          <View style={styles.track}>
            <View style={[styles.fill, { width: `${share * 100}%`, backgroundColor: share >= 1 ? palette.good : palette.accent }]} />
          </View>
          <Text style={styles.meta}>
            {money(earned)} {t('из')} {money(goal.amount)}
            {left > 0
              ? ` · ${t('осталось')} ${money(left)}`
              : ` — ${t('взята, дальше всё сверху')}`}
          </Text>
        </>
      )}
    </View>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    card: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 16,
      padding: 16,
      gap: 10,
    },
    headRow: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
    cardTitle: { color: palette.text, fontSize: FontSize.lg, fontWeight: '700' },
    editLink: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '700' },
    invite: { paddingVertical: 4 },
    inviteText: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 18 },
    editRow: { flexDirection: 'row', alignItems: 'center', gap: 8 },
    input: {
      flex: 1,
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 10,
      paddingHorizontal: 12,
      paddingVertical: 9,
      color: palette.text,
      backgroundColor: palette.background,
    },
    save: {
      backgroundColor: palette.accent,
      borderRadius: 10,
      paddingHorizontal: 14,
      paddingVertical: 10,
      alignItems: 'center',
    },
    saveText: { color: palette.accentInk, fontWeight: '700' },
    clearLink: { color: palette.danger, fontSize: FontSize.sm, fontWeight: '700' },
    track: { height: 10, borderRadius: 999, backgroundColor: palette.border, overflow: 'hidden' },
    fill: { height: '100%', borderRadius: 999 },
    meta: { color: palette.textSecondary, fontSize: FontSize.sm },
  });
