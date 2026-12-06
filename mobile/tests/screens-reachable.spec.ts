/// <reference types="node" />
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, relative } from 'node:path';

import { describe, expect, it } from 'vitest';

/*
 * Every screen has a way in.
 *
 * «Твой год» was written, registered in the stack and never linked from
 * anywhere: the only screen of twenty-five nobody could open. A screen is a
 * file under src/app, and a way in is its address written somewhere else in
 * the app — a push, a replace, an href, a route a notification maps to.
 */

const SRC = join(import.meta.dirname, '..', 'src');
const APP = join(SRC, 'app');

const files = (dir: string): string[] =>
  readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);

    return statSync(path).isDirectory() ? files(path) : name.endsWith('.tsx') || name.endsWith('.ts') ? [path] : [];
  });

/** Screens with an address of their own; the tabs are reached by the tab bar. */
const screens = (): { route: string; file: string }[] =>
  files(APP)
    .map((file) => ({ file, route: relative(APP, file).replace(/\.tsx?$/, '').replace(/\[[^\]]+\]$/, '') }))
    .filter(({ route }) => !route.startsWith('(tabs)') && !route.endsWith('_layout'))
    // Expo Router's own files, +native-intent and the like: hooks, not places to go.
    .filter(({ route }) => !route.split('/').some((part) => part.startsWith('+')))
    // The sign-in screen is where a signed-out phone is put by the guard.
    .filter(({ route }) => route !== 'login');

const writtenAddress = (route: string) => {
  const bare = route.replace(/\/$/, '');

  return new RegExp(`['"\`]/${bare.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}(?:['"\`?/]|$)`);
};

describe('the screens of the app', () => {
  it('each have a way in from somewhere else', () => {
    const sources = files(SRC).map((file) => ({ file, text: readFileSync(file, 'utf8') }));
    const closed = screens()
      .filter(({ route, file }) => !sources.some((source) => source.file !== file && writtenAddress(route).test(source.text)))
      .map(({ route }) => route);

    expect(screens().length).toBeGreaterThan(20);
    expect(closed).toEqual([]);
  });

  it('include the year, one press away from the statistics', () => {
    const stats = readFileSync(join(APP, '(tabs)', 'stats.tsx'), 'utf8');

    expect(stats).toMatch(/router\.push\('\/year'\)/);
  });
});
