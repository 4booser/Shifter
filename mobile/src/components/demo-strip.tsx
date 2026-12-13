import { useEffect, useState } from 'react';
import { StyleSheet, Text, View } from 'react-native';

import { Press } from '@/components/motion';
import { Palette, FontSize } from '@/constants/theme';
import { api } from '@/lib/api';
import type * as Wire from '@/lib/api-schema';
import { t } from '@/lib/i18n';
import { useSession } from '@/store/session';

/**
 * Says so when the account is the example one, like the site's banner, and
 * cannot be dismissed for the same reason: the one thing an example must never
 * do is let somebody keep real shifts in it. It is swept two days later, and
 * having no password, nobody can sign back into it to find them.
 */
export function DemoStrip({ palette }: { palette: Palette }) {
  const token = useSession((state) => state.session?.access_token);
  const signOut = useSession((state) => state.signOut);
  const [demo, setDemo] = useState(false);

  useEffect(() => {
    let gone = false;

    // Asked of the account rather than remembered from the press that opened
    // it: the session is renewed every quarter of an hour and does not carry it.
    void api<Pick<Wire.ProfileDto, 'is_demo'>>('/shifter/v1/account')
      .then((account) => {
        if (!gone) setDemo(account.is_demo === true);
      })
      .catch(() => undefined);

    return () => {
      gone = true;
    };
  }, [token]);

  if (!demo) return null;

  const styles = makeStyles(palette);

  return (
    <View style={styles.strip}>
      <Text style={styles.text}>
        <Text style={styles.strong}>{t('Это пример.')}</Text>{' '}
        {t('Работа в нём придумана, а аккаунт исчезнет через двое суток.')}
      </Text>
      <Press hitSlop={8} onPress={() => void signOut()}>
        <Text style={styles.leave}>{t('Выйти из примера')}</Text>
      </Press>
    </View>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    strip: {
      gap: 6,
      backgroundColor: palette.accentSoft,
      borderRadius: 14,
      paddingHorizontal: 12,
      paddingVertical: 10,
    },
    text: { color: palette.text, fontSize: FontSize.sm, lineHeight: 18 },
    strong: { fontWeight: '700' },
    leave: { color: palette.accent, fontSize: FontSize.sm, fontWeight: '700' },
  });
