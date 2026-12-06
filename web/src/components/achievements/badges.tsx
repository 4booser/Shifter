'use client';

import { useEffect, useState } from 'react';

import { calendarApi } from '@/lib/api/calendar';
import {
  ACHIEVEMENTS,
  AchievementStats,
  achievementStats,
  claimNewUnlocks,
} from '@/lib/calendar/achievements';
import { fireConfetti, stagger } from '@/lib/fx';
import { useI18n } from '@/lib/i18n';
import { useMoney } from '@/lib/settings/money';
import { pushToast } from '@/lib/toast';
import { ALL_TIME } from '@/lib/store/calendar';
import { badgeCheckBegun, badgeCheckDue, badgesChecked, knownBadgeStats } from '@/lib/calendar/badge-check';
import { sessionAccount } from '@/lib/api/http';

/** Whether a check is already waiting on its timer or on the network in this tab. */
let checking = false;

/** The latest translator, so a timer set early still speaks the right language. */
let latestTranslate: (key: string) => string = (key) => key;

/** Every day there is, worked into the badges' figures, and noted as the latest check. `current` is false where a day was written while the read was out. */
async function allTimeStats(): Promise<{ stats: AchievementStats; current: boolean }> {
  const account = sessionAccount();
  const began = badgeCheckBegun();
  const response = await calendarApi.days(ALL_TIME.from, ALL_TIME.to);
  const stats = achievementStats(response.days);

  return { stats, current: badgesChecked(account, stats, Date.now(), began) };
}

/** The quiet background check: any badge earned since the last one gets a toast and confetti, from whichever page the person is on. At most once a day, and again after a day is saved. */
export function useUnlockCheck(translate: (key: string) => string): void {
  latestTranslate = translate;

  // Module-level scheduling, deliberately without a cleanup: the shell remounts on every route change, and a…
  // Asked on every mount, which is every page: a day saved on the last one
  // makes the check due again, and the next page is where it shows.
  useEffect(() => {
    if (checking || !badgeCheckDue(sessionAccount())) return;

    checking = true;

    setTimeout(() => {
      void allTimeStats()
        .then(({ stats, current }) => {
          // Figures from before a save would claim the badges without the
          // one it earned; the next page checks again and celebrates it.
          if (!current) return;

          const fresh = claimNewUnlocks(stats);

          fresh.forEach((def, index) => {
            setTimeout(() => {
              pushToast({
                icon: def.icon,
                title: latestTranslate('Badge unlocked'),
                text: latestTranslate(def.name),
              });

              if (index === 0) fireConfetti({ y: 0.75, count: 110 });
            }, index * 900);
          });
        })
        // Not noted as checked, so the next page tries again; a missed
        // celebration keeps.
        .catch(() => undefined)
        .finally(() => {
          checking = false;
        });
    }, 2500);
  }, []);
}

/** Every badge, earned and not, with honest progress on the locked ones. */
export function BadgeWall() {
  const { t } = useI18n();
  const { format } = useMoney();
  const [stats, setStats] = useState<AchievementStats | null>(null);

  // The wall is the one place that shows the figures themselves, so it reads
  // them unless this tab has just done so and nothing was saved since.
  useEffect(() => {
    const held = knownBadgeStats();

    if (held !== null) setStats(held);
    else
      void allTimeStats()
        .then(({ stats: read }) => setStats(read))
        .catch(() => undefined);
  }, []);

  if (stats === null) return null;

  const done = ACHIEVEMENTS.filter((def) => def.progressOf(stats) >= def.target).length;

  return (
    <section className="card reveal p-4">
      <div className="mb-3 flex items-baseline justify-between">
        <h2 className="text-[1.05rem] font-bold">{t('Badges')}</h2>
        <span className="field-hint tabular">
          {done} / {ACHIEVEMENTS.length}
        </span>
      </div>
      <div className="grid grid-cols-3 gap-2 sm:grid-cols-4 lg:grid-cols-6 xl:grid-cols-7">
        {ACHIEVEMENTS.map((def, index) => {
          const progress = def.progressOf(stats);
          const unlocked = progress >= def.target;
          const share = Math.min(1, progress / def.target);

          return (
            <div key={def.id} className="badge-card reveal" data-locked={!unlocked} style={stagger(index % 10)}>
              <span className="badge-icon">{def.icon}</span>
              <strong className="text-[0.78rem] leading-tight">{t(def.name)}</strong>
              <span className="field-hint !text-[0.68rem] leading-tight">
                {def.money === true
                  ? t(def.hint).replace(/\d[\d  ]*\d/, format(def.target))
                  : t(def.hint)}
              </span>
              {!unlocked && (
                <span className="mt-1 block h-1 w-full overflow-hidden rounded-full bg-surface-2">
                  <span
                    className="block h-full rounded-full bg-(--accent) transition-[width] duration-700"
                    style={{ width: `${share * 100}%` }}
                  />
                </span>
              )}
            </div>
          );
        })}
      </div>
    </section>
  );
}
