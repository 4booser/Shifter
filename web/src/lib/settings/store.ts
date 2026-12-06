'use client';

import { create } from 'zustand';

import { DEFAULT_SETTINGS, PRERENDER_LANGUAGE, Settings, ColourScheme } from './settings';
import { remember } from '@/lib/api/http';
import { ACCENT_TOKENS, DEFAULT_ACCENT, accentTokens, fitAccent, isHex } from './accent';

const STORAGE_KEY = 'shifter.settings';

const LANGUAGES: readonly Settings['language'][] = ['en', 'ru', 'uk'];

interface SettingsState {
  settings: Settings;
  update: <K extends keyof Settings>(key: K, value: Settings[K]) => void;
  reset: () => void;
  setWeekdayShift: (weekday: number, shiftId: number | null) => void;
  clearWeekdayShifts: () => void;
  saveScheme: (scheme: ColourScheme) => void;
  deleteScheme: (id: string) => void;
}

function read(): Settings {
  // The build machine, drawing the static HTML: no visitor, so the pages are
  // written in the language the export is drawn in.
  if (typeof localStorage === 'undefined') return { ...DEFAULT_SETTINGS, language: PRERENDER_LANGUAGE };

  // A fresh browser speaks the visitor's language, not the scaffolding's.
  const spoken = (navigator.languages ?? [navigator.language ?? ''])
    .map((tag) => tag.slice(0, 2).toLowerCase())
    .find((tag) => tag === 'ru' || tag === 'uk');
  const guessed: Settings = { ...DEFAULT_SETTINGS, language: spoken ?? DEFAULT_SETTINGS.language };

  const raw = localStorage.getItem(STORAGE_KEY);

  if (!raw) return guessed;

  try {
    // Spread over the defaults so a settings file written by an older build
    // gains any new keys instead of leaving them undefined.
    const stored = { ...guessed, ...(JSON.parse(raw) as Partial<Settings>) };

    // A language the app does not speak is no choice: the browser's guess
    // stands, as the head script decides it before the app exists.
    if (!LANGUAGES.includes(stored.language)) stored.language = guessed.language;

    return stored;
  } catch {
    return { ...DEFAULT_SETTINGS };
  }
}

export const useSettings = create<SettingsState>((set) => ({
  settings: read(),
  update: (key, value) =>
    set((state) => ({ settings: { ...state.settings, [key]: value } })),
  reset: () => set({ settings: { ...DEFAULT_SETTINGS } }),
  setWeekdayShift: (weekday, shiftId) =>
    set((state) => {
      const next = { ...state.settings.weekdayShifts };

      if (shiftId === null) delete next[weekday];
      else next[weekday] = shiftId;

      return { settings: { ...state.settings, weekdayShifts: next } };
    }),
  clearWeekdayShifts: () =>
    set((state) => ({ settings: { ...state.settings, weekdayShifts: {} } })),
  saveScheme: (scheme) =>
    set((state) => {
      const existing = state.settings.colourSchemes.some((item) => item.id === scheme.id);

      return {
        settings: {
          ...state.settings,
          colourSchemes: existing
            ? state.settings.colourSchemes.map((item) => (item.id === scheme.id ? scheme : item))
            : [...state.settings.colourSchemes, scheme],
        },
      };
    }),
  deleteScheme: (id) =>
    set((state) => ({
      settings: {
        ...state.settings,
        colourSchemes: state.settings.colourSchemes.filter((scheme) => scheme.id !== id),
      },
    })),
}));

/** Persists every change and writes the choices onto the document root so plain CSS picks them up — no component… */
export function bindSettingsToDocument(): () => void {
  const apply = (settings: Settings) => {
    remember(STORAGE_KEY, JSON.stringify(settings));

    const root = document.documentElement;

    // Without this the document stays lang="en" forever, so a screen reader pronounces the whole Cyrillic interface…
    root.lang = settings.language;

    root.dataset['theme'] = settings.theme;
    root.dataset['density'] = settings.density;
    root.dataset['motion'] = settings.reduceMotion ? 'reduced' : 'full';
    root.dataset['weekends'] = settings.highlightWeekends ? 'on' : 'off';
    root.dataset['glass'] = settings.glass ? 'on' : 'off';
    root.style.setProperty('--motion', settings.reduceMotion ? '0' : `${settings.motionSpeed}`);
    root.style.setProperty('--radius', `${settings.roundness}px`);
    root.style.setProperty('--radius-lg', `${settings.roundness + 4}px`);
    root.style.setProperty('--font-size', `${settings.fontScale}px`);
    paintAccent(root, settings.accent);
  };

  apply(useSettings.getState().settings);

  const unsubscribe = useSettings.subscribe((state) => apply(state.settings));

  // «System» turns dark with the OS, and a picked accent has to be fitted to
  // the new ground when it does.
  const scheme = typeof matchMedia === 'function' ? matchMedia('(prefers-color-scheme: dark)') : null;
  const repaint = () => paintAccent(document.documentElement, useSettings.getState().settings.accent);

  scheme?.addEventListener('change', repaint);

  return () => {
    unsubscribe();
    scheme?.removeEventListener('change', repaint);
  };
}

/**
 * The accent onto the root, or nothing when it is the default: then the theme
 * in globals.css speaks, and its dark grounds carry a lighter accent of their
 * own. A colour somebody picked is written inline, moved until it clears 3 to
 * 1 against the theme's surface and page: lighter on a dark ground, darker on
 * a light one.
 */
export function paintAccent(root: HTMLElement, accent: string): void {
  // Cleared first, so what is read below is the theme's own ground and scheme.
  for (const token of ACCENT_TOKENS) root.style.removeProperty(token);

  if (!isHex(accent) || accent.trim().toUpperCase() === DEFAULT_ACCENT) return;

  const style = getComputedStyle(root);
  const grounds = ['--surface', '--bg'].map((token) => style.getPropertyValue(token).trim()).filter(isHex);
  const fitted = fitAccent(accent.trim(), grounds);

  for (const [token, value] of Object.entries(accentTokens(fitted))) root.style.setProperty(token, value);
}
