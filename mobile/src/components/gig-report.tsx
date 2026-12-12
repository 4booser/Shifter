import { useEffect, useState } from 'react';
import { StyleSheet, Switch, Text, TextInput, View } from 'react-native';

import { Press } from '@/components/motion';
import { Palette, FontSize } from '@/constants/theme';
import { api, ApiError } from '@/lib/api';
import { REPORT_REASONS, ReportReason, hiddenAnyway, reportRequest } from '@/lib/gigs';
import { t } from '@/lib/i18n';

/**
 * A complaint about a listing, and the choice never to see whoever posted it
 * again. Folded away under one quiet button at the foot of the listing: it is
 * there for the few who need it, not something to read past on every shift.
 */
export function GigReport({
  gigId,
  palette,
  onHidden,
}: {
  gigId: number;
  palette: Palette;
  /** The poster is out of sight now, so the board should look again. */
  onHidden: () => void;
}) {
  const styles = makeStyles(palette);
  const [open, setOpen] = useState(false);
  const [reason, setReason] = useState<ReportReason | null>(null);
  const [text, setText] = useState('');
  const [block, setBlock] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState<string | null>(null);
  const [sent, setSent] = useState(false);

  // Another listing is another complaint.
  useEffect(() => {
    setOpen(false);
    setReason(null);
    setText('');
    setBlock(false);
    setFailed(null);
    setSent(false);
  }, [gigId]);

  if (sent) {
    return <Text style={styles.done}>{t('Жалоба у команды. Спасибо, что сказали.')}</Text>;
  }

  if (!open) {
    return (
      <Press hitSlop={8} style={styles.opener} onPress={() => setOpen(true)}>
        <Text style={styles.openerText}>{t('Пожаловаться или скрыть')}</Text>
      </Press>
    );
  }

  const request = reportRequest(gigId, reason, text, block);

  const send = async () => {
    if (request === null) return;

    setBusy(true);
    setFailed(null);

    try {
      await api(request.path, { method: 'POST', body: request.body });

      if (block) onHidden();
      else setSent(true);
    } catch (caught) {
      // Complained already: the complaint stands, and the hiding asked for
      // this time went through on the server all the same.
      if (caught instanceof ApiError && hiddenAnyway(caught.code, block)) {
        onHidden();
        return;
      }

      setFailed(
        caught instanceof ApiError && caught.status === 409
          ? t('Вы уже жаловались на это объявление.')
          : caught instanceof ApiError
            ? caught.message
            : t('Не отправилось.'),
      );
    } finally {
      setBusy(false);
    }
  };

  return (
    <View style={styles.box}>
      <Text style={styles.heading}>{t('Что не так?')}</Text>
      {REPORT_REASONS.map((option) => (
        <Press
          selected={reason === option.id}
          key={option.id}
          style={[styles.reason, reason === option.id && styles.reasonOn]}
          onPress={() => setReason(reason === option.id ? null : option.id)}
        >
          <Text style={[styles.reasonText, reason === option.id && styles.reasonTextOn]}>{t(option.label)}</Text>
        </Press>
      ))}

      {reason !== null && (
        <TextInput
          style={styles.input}
          value={text}
          onChangeText={setText}
          maxLength={300}
          multiline
          placeholder={t('Пара слов, если хотите')}
          placeholderTextColor={palette.textSecondary}
        />
      )}

      <View style={styles.blockRow}>
        <Text style={styles.blockText}>
          {t('Скрыть этого человека: вы не увидите друг друга на бирже и не сможете откликнуться друг другу.')}
        </Text>
        <Switch value={block} onValueChange={setBlock} />
      </View>

      <Text style={styles.hint}>{t('Команда читает каждую жалобу. Кто её отправил, никому не сообщается.')}</Text>

      {failed !== null && <Text style={styles.error}>{failed}</Text>}

      <Press
        style={[styles.send, (busy || request === null) && { opacity: 0.5 }]}
        disabled={busy || request === null}
        onPress={() => void send()}
      >
        <Text style={styles.sendText}>
          {busy ? t('Отправляем…') : reason === null && block ? t('Просто скрыть') : t('Отправить жалобу')}
        </Text>
      </Press>
    </View>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    opener: { alignSelf: 'center', paddingVertical: 10, marginTop: 18 },
    openerText: { color: palette.textSecondary, fontSize: FontSize.sm, textDecorationLine: 'underline' },
    done: { color: palette.textSecondary, fontSize: FontSize.sm, textAlign: 'center', marginTop: 18 },
    box: {
      marginTop: 18,
      gap: 8,
      borderTopColor: palette.border,
      borderTopWidth: 1,
      paddingTop: 14,
    },
    heading: { color: palette.text, fontSize: FontSize.base, fontWeight: '700' },
    reason: {
      borderWidth: 1,
      borderColor: palette.border,
      borderRadius: 12,
      paddingHorizontal: 12,
      paddingVertical: 10,
    },
    reasonOn: { borderColor: palette.danger },
    reasonText: { color: palette.text, fontSize: FontSize.md },
    reasonTextOn: { color: palette.danger, fontWeight: '700' },
    input: {
      backgroundColor: palette.backgroundElement,
      borderColor: palette.border,
      borderWidth: 1,
      borderRadius: 12,
      paddingHorizontal: 14,
      paddingVertical: 12,
      color: palette.text,
      fontSize: FontSize.base,
      minHeight: 70,
      textAlignVertical: 'top',
    },
    blockRow: { flexDirection: 'row', alignItems: 'center', gap: 12, marginTop: 4 },
    blockText: { flex: 1, color: palette.text, fontSize: FontSize.md, lineHeight: 19 },
    hint: { color: palette.textSecondary, fontSize: FontSize.xs },
    error: { color: palette.danger, fontSize: FontSize.sm },
    send: {
      borderColor: palette.danger,
      borderWidth: 1,
      borderRadius: 999,
      paddingVertical: 13,
      alignItems: 'center',
      marginTop: 6,
    },
    sendText: { color: palette.danger, fontSize: FontSize.base, fontWeight: '700' },
  });
