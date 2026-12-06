import '../../global.css';
import { Stack, router } from 'expo-router';
import * as SplashScreen from 'expo-splash-screen';
import { useEffect, useRef } from 'react';
import { useColorScheme } from 'react-native';
import { StatusBar } from 'expo-status-bar';
import { GestureHandlerRootView } from 'react-native-gesture-handler';

import { LockGate } from '@/components/lock-gate';
import { StopScreen } from '@/components/stop-screen';
import { ADDRESS_FAULT } from '@/lib/api';
import { takeInvite } from '@/lib/invite-link';
import { followLanguage, registerForPush, wireNotificationTaps } from '@/lib/notifications';
import { useUpdateGate, watchForUpdates } from '@/lib/update-gate';
// Imported for its side effect: the task has to be defined at module load,
// before the system ever calls it, and it is defined nowhere else.
import '@/lib/wage-watch';
import { watchLiveShift } from '@/lib/live-activity';
import { useEye } from '@/lib/eye';
import { useLang } from '@/lib/i18n';
import { useMono } from '@/store/mono';
import { useSession } from '@/store/session';

SplashScreen.preventAutoHideAsync();

export default function RootLayout() {
  const scheme = useColorScheme();
  const session = useSession((state) => state.session);
  const hydrate = useSession((state) => state.hydrate);

  useEffect(() => {
    void hydrate();
  }, [hydrate]);

  useEffect(() => {
    if (session !== undefined) void SplashScreen.hideAsync();
  }, [session]);

  // Whether the server still takes this build, asked on start and on every
  // return to the app. A build pointed at the wrong server asks nothing.
  useEffect(() => (ADDRESS_FAULT === null ? watchForUpdates() : undefined), []);

  const verdict = useUpdateGate((state) => state.verdict);
  const storeUrl = useUpdateGate((state) => state.storeUrl);

  // An invite link opened before anybody was signed in: once somebody is,
  // the rota tab opens with its code. After the sign-in screen has gone, not
  // during: the guard below swaps the screens on the same change.
  useEffect(() => {
    if (session === null || session === undefined) return;

    const invite = takeInvite();

    if (invite === null) return;

    const timer = setTimeout(() => router.push({ pathname: '/schedule', params: { join: invite } }), 0);

    return () => clearTimeout(timer);
  }, [session]);

  /* Simulator convenience only, the sibling of EXPO_PUBLIC_AUTOLOGIN: EXPO_PUBLIC_START_AT="/(tabs)/stats" opens… */
  const jumped = useRef(false);

  useEffect(() => {
    const at = process.env.EXPO_PUBLIC_START_AT;

    if (!__DEV__ || at === undefined || at === '' || jumped.current) return;
    if (session === undefined || session === null) return;

    jumped.current = true;
    router.replace(at as Parameters<typeof router.replace>[0]);
  }, [session]);

  // The push address is offered once there is somebody to notify, and the
  // taps are wired for the app's whole life.
  useEffect(() => {
    if (session === null || session === undefined) return;

    void registerForPush(useLang.getState().lang);

    const stopTaps = wireNotificationTaps();
    // A language chosen in settings reaches the pushes at once; this layout
    // is not mounted again for it, so the call above would not run.
    const stopLanguage = followLanguage();
    // The lock screen follows the store for the app's whole life, so the four
    // places a shift changes never have to remember to say so.
    const stopShift = watchLiveShift();

    return () => {
      stopTaps?.();
      stopLanguage();
      stopShift();
    };
  }, [session]);

  // Keychain still being read: the splash is covering everything anyway.
  const lang = useLang((state) => state.lang);
  const eyeIsShut = useEye((state) => state.shut);

  useEffect(() => {
    if (session === null || session === undefined) return;

    void useMono.getState().hydrate();
  }, [session]);

  if (session === undefined) return null;

  if (ADDRESS_FAULT !== null) return <StopScreen reason="address" fault={ADDRESS_FAULT} />;

  if (verdict === 'required') return <StopScreen reason="update" storeUrl={storeUrl} />;

  return (
    // Gesture handler needs a root of its own, and the calendar's paint gesture is the first thing in the app to…
    <GestureHandlerRootView key={`${lang}:${eyeIsShut ? 'shut' : 'open'}`} style={{ flex: 1 }}>
      <LockGate>
        <StatusBar style={scheme === 'dark' ? 'light' : 'dark'} />
        <Stack screenOptions={{ headerShown: false }}>
          <Stack.Protected guard={session !== null}>
            <Stack.Screen name="(tabs)" />
            <Stack.Screen name="day/[date]" options={{ presentation: 'modal' }} />
            <Stack.Screen name="live" options={{ presentation: 'fullScreenModal' }} />
            <Stack.Screen name="import" options={{ presentation: 'modal' }} />
            <Stack.Screen name="settings" options={{ presentation: 'modal' }} />
            <Stack.Screen name="settings-keys" options={{ presentation: 'modal' }} />
            <Stack.Screen name="settings-alerts" options={{ presentation: 'modal' }} />
            <Stack.Screen name="settings-data" options={{ presentation: 'modal' }} />
            <Stack.Screen name="report" options={{ presentation: 'modal' }} />
            <Stack.Screen name="assistant" options={{ presentation: 'modal' }} />
            <Stack.Screen name="year" options={{ presentation: 'modal' }} />
            <Stack.Screen name="templates" options={{ presentation: 'modal' }} />
            <Stack.Screen name="places" options={{ presentation: 'modal' }} />
            <Stack.Screen name="search" options={{ presentation: 'modal' }} />
            <Stack.Screen name="board" options={{ presentation: 'modal' }} />
            <Stack.Screen name="crew" options={{ presentation: 'modal' }} />
            <Stack.Screen name="team" options={{ presentation: 'modal' }} />
            <Stack.Screen name="costs" options={{ presentation: 'modal' }} />
            <Stack.Screen name="roster" options={{ presentation: 'modal' }} />
          </Stack.Protected>
          <Stack.Protected guard={session === null}>
            <Stack.Screen name="login" />
          </Stack.Protected>
          {/* Open to everybody: it sends whoever is signed out to sign in, and keeps the code for after. */}
          <Stack.Screen name="join" />
        </Stack>
      </LockGate>
    </GestureHandlerRootView>
  );
}
