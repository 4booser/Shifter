/// <reference types="node" />
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

/*
 * Autolinking links one copy of each native module: the shallowest. A second
 * copy nested under some package (expo-auth-session once brought its own
 * expo-constants) is never linked, so its JavaScript ends up talking to a
 * native module of a different patch, and expo-doctor turns red. Nothing in the
 * build notices, so the lock file is read here instead, where CI runs on every
 * pull request. This is deliberately offline: whether the versions lag behind
 * the SDK depends on what Expo released this week, not on the change being
 * checked, and is left to the weekly dependency updates.
 */

const ROOT = join(import.meta.dirname, '..');

type Lock = { packages: Record<string, { version?: string }> };

/** What a package directory carries when autolinking would pick it up. */
const looksNative = (dir: string): boolean => {
  if (!existsSync(dir)) return false;
  if (existsSync(join(dir, 'expo-module.config.json'))) return true;
  if (existsSync(join(dir, 'react-native.config.js'))) return true;
  if (existsSync(join(dir, 'android', 'build.gradle'))) return true;

  return readdirSync(dir).some((name) => name.endsWith('.podspec'));
};

/**
 * The nested copies of native modules a lock file would install: by name, the
 * native modules the app links (each of them is one of its own dependencies),
 * and, where the packages are installed, anything nested that carries a
 * native build. Not a name pattern: a JavaScript-only expo-* package nested
 * under the CLI is nothing autolinking cares about, and neither is a second
 * copy of a plain JavaScript library.
 */
export const nativeDuplicates = (
  lock: Lock,
  direct: Set<string>,
  installed: (path: string) => boolean = () => false,
): string[] =>
  Object.keys(lock.packages)
    .filter((path) => path.split('node_modules/').length > 2)
    .filter((path) => {
      const name = path.slice(path.lastIndexOf('node_modules/') + 'node_modules/'.length);

      return direct.has(name) || installed(path);
    })
    .sort();

describe('the lock file holds one copy of each native module', () => {
  const lock = JSON.parse(readFileSync(join(ROOT, 'package-lock.json'), 'utf8')) as Lock;
  const manifest = JSON.parse(readFileSync(join(ROOT, 'package.json'), 'utf8')) as {
    dependencies: Record<string, string>;
  };
  // The ones whose installed copy has a native build: the modules autolinking links.
  const direct = new Set(
    Object.keys(manifest.dependencies).filter((name) => looksNative(join(ROOT, 'node_modules', name))),
  );

  it('has no native module nested under another package', () => {
    expect(nativeDuplicates(lock, direct, (path) => looksNative(join(ROOT, path)))).toEqual([]);
  });

  it('knows the app’s native modules by their installed copies', () => {
    expect(direct.has('expo-constants')).toBe(true);
    expect(direct.has('expo-web-browser')).toBe(true);
    expect(direct.has('zustand')).toBe(false);
  });

  it('catches the nested copies the Google sign-in once brought in', () => {
    const before: Lock = {
      packages: {
        '': {},
        'node_modules/expo-constants': { version: '57.0.16' },
        'node_modules/expo-auth-session': { version: '57.0.12' },
        'node_modules/expo-auth-session/node_modules/expo-constants': { version: '57.0.18' },
        'node_modules/expo-auth-session/node_modules/expo-web-browser': { version: '57.0.3' },
        'node_modules/expo/node_modules/@expo/cli': { version: '57.0.1' },
        'node_modules/@expo/cli/node_modules/expo-server': { version: '57.0.2' },
        'node_modules/nativewind/node_modules/zustand': { version: '4.5.7' },
        'node_modules/@babel/core/node_modules/semver': { version: '6.3.1' },
      },
    };

    expect(nativeDuplicates(before, direct)).toEqual([
      'node_modules/expo-auth-session/node_modules/expo-constants',
      'node_modules/expo-auth-session/node_modules/expo-web-browser',
    ]);
  });
});
