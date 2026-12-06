import { Ionicons } from '@expo/vector-icons';
import { Tabs, useSegments } from 'expo-router';
import { useEffect } from 'react';
import { useColorScheme } from 'react-native';

import { TabBar } from '@/components/tab-bar';
import { ADDRESS_FAULT, ANSWER_WAIT_MS, API_BASE, clientHeaders, within } from '@/lib/api';
import { Colors } from '@/constants/theme';
import { t } from '@/lib/i18n';

/** Route to icon, in one place. */
const ICONS: Record<string, keyof typeof Ionicons.glyphMap> = {
  index: 'calendar',
  schedule: 'people',
  gigs: 'sparkles',
  payouts: 'wallet',
  bank: 'card',
  stats: 'stats-chart',
};

/** The tab route as the counter names it. Anything else is not counted. */
const SEEN: Record<string, string> = {
  index: 'calendar',
  schedule: 'schedule',
  gigs: 'gigs',
  payouts: 'payouts',
  bank: 'bank',
  stats: 'stats',
};

export default function TabsLayout() {
  const scheme = useColorScheme();
  const palette = Colors[scheme === 'dark' ? 'dark' : 'light'];
  const segment = useSegments();

  /** One integer, so decisions about what to build next stop being guesses. */
  useEffect(() => {
    const screen = SEEN[segment[segment.length - 1] ?? ''] ?? null;

    if (screen === null || ADDRESS_FAULT !== null) return;

    void fetch(`${API_BASE}/shifter/v1/status/seen`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', ...clientHeaders() },
      body: JSON.stringify({ screen }),
      ...within(ANSWER_WAIT_MS),
    }).catch(() => undefined);
  }, [segment]);

  return (
    <Tabs
      screenOptions={{ headerShown: false }}
      tabBar={(props) => <TabBar {...props} palette={palette} icons={ICONS} />}
    >
      <Tabs.Screen
        name="index"
        options={{
          title: t('Календарь'),
        }}
      />
      <Tabs.Screen
        name="schedule"
        options={{
          title: t('График'),
        }}
      />
      <Tabs.Screen
        name="gigs"
        options={{
          title: t('Подработки'),
        }}
      />
      <Tabs.Screen
        name="payouts"
        options={{
          title: t('Выплаты'),
        }}
      />
      <Tabs.Screen
        name="bank"
        options={{
          title: t('Банк'),
        }}
      />
      <Tabs.Screen
        name="stats"
        options={{
          title: t('Статистика'),
        }}
      />
    </Tabs>
  );
}
