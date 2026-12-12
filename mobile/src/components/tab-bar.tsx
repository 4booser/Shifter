import { Ionicons } from '@expo/vector-icons';
// Through expo-router rather than from @react-navigation directly: the router re-exports the navigator it…
import type { BottomTabBarProps } from 'expo-router/build/react-navigation/bottom-tabs';
import { useEffect } from 'react';
import { Platform, Pressable, StyleSheet, Text, useWindowDimensions, View } from 'react-native';
import Animated, { useAnimatedStyle, useSharedValue, withSpring } from 'react-native-reanimated';
import { useSafeAreaInsets } from 'react-native-safe-area-context';

import { Palette, FontSize } from '@/constants/theme';
import { buzz } from '@/lib/haptics';

const PILL_HEIGHT = 30;

/** The bar that is on screen the whole time. */
export function TabBar({
  state,
  descriptors,
  navigation,
  palette,
  icons,
}: BottomTabBarProps & {
  palette: Palette;
  /** Route name to icon, so the bar owns no knowledge of the screens. */
  icons: Record<string, keyof typeof Ionicons.glyphMap>;
}) {
  const insets = useSafeAreaInsets();
  const { width } = useWindowDimensions();
  const styles = makeStyles(palette);

  const count = state.routes.length;
  const slot = width / count;
  const pillWidth = Math.min(slot - 18, 62);
  const at = useSharedValue(state.index);

  useEffect(() => {
    at.value = withSpring(state.index, { damping: 18, stiffness: 210, mass: 0.6 });
  }, [state.index, at]);

  const pill = useAnimatedStyle(() => ({
    transform: [{ translateX: at.value * slot + (slot - pillWidth) / 2 }],
  }));

  // iOS has a trait for a tab bar and none for a tab: its buttons inside a
  // «tabbar» are read as «tab, 2 of 6», and «selected» from the state. A
  // browser wants the ARIA pair instead, a tablist holding tabs.
  const web = Platform.OS === 'web';

  return (
    <View
      style={[styles.bar, { paddingBottom: insets.bottom || 8 }]}
      {...(web ? { role: 'tablist' as const } : { accessibilityRole: 'tabbar' as const })}
    >
      <Animated.View
        style={[styles.pill, { width: pillWidth, height: PILL_HEIGHT }, pill]}
        pointerEvents="none"
      />

      {state.routes.map((route, index) => {
        const { options } = descriptors[route.key];
        const label = typeof options.title === 'string' ? options.title : route.name;
        const active = state.index === index;

        return (
          <Pressable
            key={route.key}
            style={styles.tab}
            // aria-selected rather than accessibilityState: the native side
            // reads either, the web build only this one.
            role={web ? 'tab' : 'button'}
            aria-selected={active}
            accessibilityLabel={label}
            onPress={() => {
              const event = navigation.emit({
                type: 'tabPress',
                target: route.key,
                canPreventDefault: true,
              });

              if (active || event.defaultPrevented) return;

              buzz.choose();
              navigation.navigate(route.name);
            }}
          >
            <Ionicons
              // The filled variant for the tab you are on: the difference
              // reads at a glance where a colour change alone does not.
              name={active ? icons[route.name] : (`${icons[route.name]}-outline` as never)}
              size={21}
              color={active ? palette.accent : palette.textSecondary}
            />
            <Text
              style={[styles.label, active && styles.labelOn]}
              numberOfLines={1}
              adjustsFontSizeToFit
            >
              {label}
            </Text>
          </Pressable>
        );
      })}
    </View>
  );
}

const makeStyles = (palette: Palette) =>
  StyleSheet.create({
    bar: {
      flexDirection: 'row',
      backgroundColor: palette.backgroundElement,
      borderTopWidth: 1,
      borderTopColor: palette.border,
      paddingTop: 8,
    },
    pill: {
      position: 'absolute',
      top: 4,
      left: 0,
      borderRadius: 12,
      backgroundColor: palette.accentSoft,
    },
    tab: { flex: 1, alignItems: 'center', gap: 3, paddingHorizontal: 2 },
    label: { color: palette.textSecondary, fontSize: FontSize.micro, fontWeight: '600' },
    labelOn: { color: palette.accent, fontWeight: '800' },
  });
