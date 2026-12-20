import { ReactNode } from 'react';
import { Text } from 'react-native';

import { Press } from '@/components/motion';
import { Palette } from '@/constants/theme';
import { t } from '@/lib/i18n';
import { RosterPosition, togglePosition } from '@/lib/roster';

import { ChipScroll } from './sheet';
import { makeRosterStyles } from './styles';

/**
 * A person's positions as chips, any number of them on. The first one picked
 * is the main one, which the schedule files them under, so once there are two
 * it says so. «Без должности» takes them all off. Anything after the chips,
 * such as «+ Новая должность», rides at the end of the same row.
 */
export function PositionChips({
  ids,
  positions,
  palette,
  onChange,
  children,
}: {
  ids: number[];
  positions: RosterPosition[];
  palette: Palette;
  onChange: (ids: number[]) => void;
  children?: ReactNode;
}) {
  const styles = makeRosterStyles(palette);

  return (
    <ChipScroll palette={palette}>
      {[null, ...positions].map((position) => {
        const on = position === null ? ids.length === 0 : ids.includes(position.id);
        const main = position !== null && ids.length > 1 && ids[0] === position.id;
        const name = position?.name ?? t('Без должности');

        return (
          <Press
            selected={on}
            key={position?.id ?? 'none'}
            style={[styles.chipSmall, on && styles.chipOn]}
            accessibilityLabel={main ? `${name}, ${t('основная')}` : name}
            onPress={() => onChange(togglePosition(ids, position?.id ?? null))}
          >
            <Text style={[styles.chipSmallText, on && styles.chipTextOn]} numberOfLines={1}>
              {main ? `${name} · ${t('основная')}` : name}
            </Text>
          </Press>
        );
      })}
      {children}
    </ChipScroll>
  );
}

/** Which of a person's positions one day is worked at: one of them always on. */
export function DayPositionChips({
  ids,
  value,
  positions,
  palette,
  onChange,
}: {
  ids: number[];
  value: number | null;
  positions: RosterPosition[];
  palette: Palette;
  onChange: (id: number) => void;
}) {
  const styles = makeRosterStyles(palette);
  const held = ids
    .map((id) => positions.find((one) => one.id === id))
    .filter((one): one is RosterPosition => one !== undefined);

  return (
    <ChipScroll palette={palette}>
      {held.map((position) => {
        const on = position.id === value;

        return (
          <Press
            selected={on}
            key={position.id}
            style={[styles.chipSmall, on && styles.chipOn]}
            onPress={() => onChange(position.id)}
          >
            <Text style={[styles.chipSmallText, on && styles.chipTextOn]} numberOfLines={1}>
              {position.name}
            </Text>
          </Press>
        );
      })}
    </ChipScroll>
  );
}
