import { Ionicons } from '@expo/vector-icons';
import { Linking, Platform, Pressable, StyleSheet, Text, useColorScheme, View } from 'react-native';

import { Colors, FontSize } from '@/constants/theme';
import { API_BASE } from '@/lib/api';
import { t } from '@/lib/i18n';

/**
 * The two reasons the app shows nothing but one screen: a build the server
 * no longer supports, and a build that points at an address a released app
 * must not use. Drawn the way the lock is, over nothing.
 */
export function StopScreen(
  props: { reason: 'update'; storeUrl: string | null } | { reason: 'address'; fault: string },
) {
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const styles = makeStyles(palette);
  const store = Platform.OS === 'ios' ? 'App Store' : 'Google Play';

  if (props.reason === 'address') {
    return (
      <View style={styles.screen}>
        <Ionicons name="warning-outline" size={54} color={palette.danger} />
        <Text style={styles.title}>{t('Эта сборка не может работать')}</Text>
        <Text style={styles.lead}>
          {t('В неё вписан адрес сервера, которым выпущенное приложение пользоваться не должно. Её нужно пересобрать.')}
        </Text>
        <Text style={styles.detail}>{`${API_BASE} · ${props.fault}`}</Text>
      </View>
    );
  }

  const { storeUrl } = props;

  return (
    <View style={styles.screen}>
      <Ionicons name="arrow-up-circle-outline" size={54} color={palette.accent} />
      <Text style={styles.title}>{t('Нужна новая версия')}</Text>
      <Text style={styles.lead}>
        {t('Эта версия Shifter больше не работает с сервером. Обновите приложение, чтобы продолжить.')}
      </Text>
      {storeUrl !== null ? (
        <Pressable style={styles.button} onPress={() => void Linking.openURL(storeUrl)}>
          <Text style={styles.buttonText}>{`${t('Обновить в')} ${store}`}</Text>
        </Pressable>
      ) : (
        <Text style={styles.detail}>{`${t('Обновите его в')} ${store}.`}</Text>
      )}
    </View>
  );
}

const makeStyles = (palette: (typeof Colors)['light']) =>
  StyleSheet.create({
    screen: {
      flex: 1,
      backgroundColor: palette.background,
      alignItems: 'center',
      justifyContent: 'center',
      gap: 12,
      padding: 32,
    },
    title: { color: palette.text, fontSize: FontSize['3xl'], fontWeight: '800', textAlign: 'center' },
    lead: { color: palette.textSecondary, fontSize: FontSize.base, lineHeight: 21, textAlign: 'center' },
    detail: { color: palette.textSecondary, fontSize: FontSize.sm, lineHeight: 18, textAlign: 'center' },
    button: {
      backgroundColor: palette.accent,
      borderRadius: 999,
      paddingHorizontal: 34,
      paddingVertical: 14,
      marginTop: 10,
    },
    buttonText: { color: palette.accentInk, fontSize: FontSize.lg, fontWeight: '700' },
  });
