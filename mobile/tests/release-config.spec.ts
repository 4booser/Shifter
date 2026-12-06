/// <reference types="node" />
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { inflateSync } from 'node:zlib';

import { afterEach, describe, expect, it, vi } from 'vitest';

import appConfig, { bundleProblem, releaseProblems } from '../app.config';
import { addressFault } from '@/lib/client-version';

/*
 * The release build's configuration, read as files. None of it runs until a
 * build is made in the owner's accounts, so a mistake here used to surface as
 * a store rejection or as an app that quietly talks to the phone's own
 * localhost. These are the rules that keep it from getting that far.
 */

const root = path.resolve(import.meta.dirname, '..');
const read = (file: string) => readFileSync(path.join(root, file), 'utf8');
const APP = JSON.parse(read('app.json')).expo;
const EAS = JSON.parse(read('eas.json'));

/** What a production build on a laptop or a build server would read, with only the given settings. */
const evaluate = (extra: Record<string, unknown>, env: Record<string, string>) => {
  for (const [key, value] of Object.entries(env)) vi.stubEnv(key, value);

  return appConfig({ config: { ...APP, extra: { ...APP.extra, ...extra } } } as never);
};

afterEach(() => {
  vi.unstubAllEnvs();
});

describe('the address a build talks to', () => {
  it('is the production site in app.json, which is what a build without settings uses', () => {
    expect(APP.extra.apiBase).toBe('https://shifter.ink');
    expect(addressFault(APP.extra.apiBase, false)).toBeNull();
  });

  it.each(['development', 'preview', 'production'])('is a public https address in the %s profile', (profile) => {
    const base = EAS.build[profile].env.EXPO_PUBLIC_API_BASE;

    expect(addressFault(base, false)).toBeNull();
  });
});

describe('versions and updates', () => {
  it('numbers builds on the EAS side and raises the number for every store build', () => {
    expect(EAS.cli.appVersionSource).toBe('remote');
    expect(EAS.build.production.autoIncrement).toBe(true);
  });

  it('sends an update only to builds of the same app version, each on its own channel', () => {
    expect(APP.runtimeVersion).toEqual({ policy: 'appVersion' });
    expect(EAS.build.production.channel).toBe('production');
    expect(EAS.build.preview.channel).toBe('preview');
  });

  it('asks for updates from the EAS project once there is one, and nowhere before', () => {
    expect(evaluate({ eas: { projectId: 'abc-123' } }, {}).updates).toMatchObject({ url: 'https://u.expo.dev/abc-123' });
    expect(evaluate({}, {}).updates).toMatchObject({ enabled: false });
  });
});

describe('a store build', () => {
  it('is refused without the EAS project, with a sentence saying so', () => {
    expect(() => evaluate({}, { EAS_BUILD_PROFILE: 'production', EAS_BUILD_PLATFORM: 'ios' })).toThrow(
      /extra\.eas\.projectId is not set/,
    );
  });

  it('is refused for Android without the Firebase file that gives it a push token', () => {
    // A folder with no google-services.json in it, whatever a laptop keeps beside app.json.
    const bare = path.join(root, 'tests', 'stubs');

    expect(
      releaseProblems(
        { ...APP, extra: { ...APP.extra, eas: { projectId: 'abc-123' } } },
        { EAS_BUILD_PLATFORM: 'android' },
        bare,
      ),
    ).toEqual([expect.stringMatching(/google-services\.json/)]);
  });

  it('is refused with an address that is not public https', () => {
    expect(
      releaseProblems(
        { ...APP, extra: { eas: { projectId: 'abc-123' } } },
        { EXPO_PUBLIC_API_BASE: 'http://192.168.1.20:5208', EAS_BUILD_PLATFORM: 'ios' },
        root,
      ),
    ).toEqual([expect.stringMatching(/not a public https address/)]);
  });

  it('goes ahead with all of them, and hands Android its Firebase file', () => {
    const config = evaluate(
      { eas: { projectId: 'abc-123' } },
      { EAS_BUILD_PROFILE: 'production', EAS_BUILD_PLATFORM: 'android', GOOGLE_SERVICES_JSON: '/tmp/google-services.json' },
    );

    expect(config.android?.googleServicesFile).toBe('/tmp/google-services.json');
  });

  it('is what the production profile marks, on a laptop as on the build server', () => {
    expect(EAS.build.production.env.SHIFTER_STORE_BUILD).toBe('1');
    expect(() => evaluate({}, { SHIFTER_STORE_BUILD: '1' })).toThrow(/extra\.eas\.projectId is not set/);
    // Which platform is only certain on the server, where Android is held to its file.
    expect(() => evaluate({ eas: { projectId: 'abc-123' } }, { SHIFTER_STORE_BUILD: '1' })).not.toThrow();
  });

  it('is not what a preview or a laptop build is held to', () => {
    expect(() => evaluate({}, { EAS_BUILD_PROFILE: 'preview' })).not.toThrow();
    expect(() => evaluate({}, {})).not.toThrow();
  });
});

describe('what the stores look at', () => {
  it('asks for no microphone on Android, and keeps it on iOS for dictation', () => {
    expect(APP.android.blockedPermissions).toContain('android.permission.RECORD_AUDIO');
    expect(APP.ios.infoPlist.NSMicrophoneUsageDescription).toBeTruthy();

    // false here would delete the iOS sentence too, and dictation with it.
    const picker = APP.plugins.find((plugin: unknown) => Array.isArray(plugin) && plugin[0] === 'expo-image-picker');

    expect(picker[1].microphonePermission).toBeUndefined();
  });

  it('gives a reason for the shared App Group, in the app and in the widget', () => {
    const app = APP.ios.privacyManifests.NSPrivacyAccessedAPITypes.find(
      (entry: { NSPrivacyAccessedAPIType: string }) => entry.NSPrivacyAccessedAPIType === 'NSPrivacyAccessedAPICategoryUserDefaults',
    );

    expect(app.NSPrivacyAccessedAPITypeReasons).toEqual(expect.arrayContaining(['CA92.1', '1C8F.1']));

    const widget = read('targets/widget/PrivacyInfo.xcprivacy');

    expect(widget).toContain('<string>NSPrivacyAccessedAPICategoryUserDefaults</string>');
    expect(widget).toContain('<string>1C8F.1</string>');
  });

  it('opens only the invite links in the app, on both hosts', () => {
    expect(APP.ios.associatedDomains).toEqual(['applinks:shifter.ink', 'applinks:www.shifter.ink']);

    const [filter] = APP.android.intentFilters;

    expect(filter.autoVerify).toBe(true);
    expect(filter.data).toEqual([
      { scheme: 'https', host: 'shifter.ink', pathPrefix: '/join' },
      { scheme: 'https', host: 'www.shifter.ink', pathPrefix: '/join' },
    ]);
  });
});

/** The pixels of an 8-bit RGBA PNG, unfiltered. Enough of the format for one icon. */
function rgba(file: string): { width: number; height: number; pixels: Uint8Array } {
  const bytes = readFileSync(path.join(root, file));
  let offset = 8;
  let width = 0;
  let height = 0;
  const data: Buffer[] = [];

  while (offset < bytes.length) {
    const length = bytes.readUInt32BE(offset);
    const type = bytes.toString('ascii', offset + 4, offset + 8);
    const body = bytes.subarray(offset + 8, offset + 8 + length);

    if (type === 'IHDR') {
      width = body.readUInt32BE(0);
      height = body.readUInt32BE(4);
      expect([body[8], body[9]]).toEqual([8, 6]);
    }

    if (type === 'IDAT') data.push(body);

    offset += length + 12;
  }

  const raw = inflateSync(Buffer.concat(data));
  const stride = width * 4;
  const pixels = new Uint8Array(height * stride);

  for (let y = 0; y < height; y += 1) {
    const filter = raw[y * (stride + 1)];

    for (let x = 0; x < stride; x += 1) {
      const value = raw[y * (stride + 1) + 1 + x];
      const left = x >= 4 ? pixels[y * stride + x - 4] : 0;
      const up = y > 0 ? pixels[(y - 1) * stride + x] : 0;
      const corner = x >= 4 && y > 0 ? pixels[(y - 1) * stride + x - 4] : 0;
      const paeth = () => {
        const p = left + up - corner;
        const [a, b, c] = [Math.abs(p - left), Math.abs(p - up), Math.abs(p - corner)];

        return a <= b && a <= c ? left : b <= c ? up : corner;
      };
      const predicted = [0, left, up, (left + up) >> 1, paeth()][filter];

      pixels[y * stride + x] = (value + predicted) & 0xff;
    }
  }

  return { width, height, pixels };
}

describe('the Android notification icon', () => {
  const plugin = APP.plugins.find((entry: unknown) => Array.isArray(entry) && entry[0] === 'expo-notifications');
  const icon = rgba(plugin[1].icon);

  it('is at least 96 pixels across', () => {
    expect(icon.width).toBeGreaterThanOrEqual(96);
    expect(icon.height).toBeGreaterThanOrEqual(96);
  });

  it('is a white figure on nothing, which is all Android draws of it, not a filled circle', () => {
    let clear = 0;
    let drawn = 0;

    for (let i = 0; i < icon.pixels.length; i += 4) {
      const [r, g, b, a] = icon.pixels.subarray(i, i + 4);

      if (a === 0) clear += 1;
      else {
        drawn += 1;
        expect([r, g, b]).toEqual([255, 255, 255]);
      }
    }

    const total = icon.width * icon.height;

    // A calendar's outline and one day, not a disc: most of the square is clear.
    expect(clear / total).toBeGreaterThan(0.6);
    expect(drawn / total).toBeGreaterThan(0.1);
  });
});

describe('a bundle made for release', () => {
  it('is refused with a laptop’s address, which eas update would send to every phone', () => {
    expect(bundleProblem({ NODE_ENV: 'production', EXPO_PUBLIC_API_BASE: 'http://192.168.1.20:5208' })).toMatch(
      /\.env\.development\.local/,
    );
    expect(() =>
      evaluate({}, { NODE_ENV: 'production', EXPO_PUBLIC_API_BASE: 'http://192.168.1.20:5208' }),
    ).toThrow(/must not use/);
  });

  it('goes ahead with the production site or with no address set, and in development with anything', () => {
    expect(bundleProblem({ NODE_ENV: 'production', EXPO_PUBLIC_API_BASE: 'https://shifter.ink' })).toBeNull();
    expect(bundleProblem({ NODE_ENV: 'production' })).toBeNull();
    expect(bundleProblem({ NODE_ENV: 'development', EXPO_PUBLIC_API_BASE: 'http://192.168.1.20:5208' })).toBeNull();
  });
});

describe('the system’s permission dialogs', () => {
  /*
   * iOS writes these itself, from the build, before the app has said a word:
   * the app's own language switch never reaches them. They follow the
   * phone's language through the locale files, which prebuild turns into
   * InfoPlist.strings, and every dialog the build asks for needs a line in each.
   */
  const plugin = (name: string) =>
    (APP.plugins as unknown[]).find((entry) => Array.isArray(entry) && entry[0] === name) as
      | [string, Record<string, string>]
      | undefined;

  const asked: Record<string, string> = {
    NSCameraUsageDescription: plugin('expo-image-picker')![1].cameraPermission,
    NSPhotoLibraryUsageDescription: plugin('expo-image-picker')![1].photosPermission,
    NSFaceIDUsageDescription: plugin('expo-local-authentication')![1].faceIDPermission,
    ...Object.fromEntries(
      Object.entries(APP.ios.infoPlist as Record<string, unknown>).filter(([key]) => key.endsWith('UsageDescription')),
    ),
  };

  const locale = (code: string) => JSON.parse(read(APP.locales[code])).ios as Record<string, string>;

  it('come in Russian and Ukrainian, chosen by the phone’s language', () => {
    expect(Object.keys(APP.locales).sort()).toEqual(['ru', 'uk']);
    expect(APP.ios.infoPlist.CFBundleAllowMixedLocalizations).toBe(true);
  });

  it('say in Russian exactly what the build itself says', () => {
    expect(locale('ru')).toEqual(asked);
  });

  it('say every one of them in Ukrainian', () => {
    const uk = locale('uk');

    expect(Object.keys(uk).sort()).toEqual(Object.keys(asked).sort());

    for (const [key, text] of Object.entries(uk)) {
      expect(text, key).not.toBe(asked[key]);
      // Letters Ukrainian does not have: a line left in Russian has them.
      expect(text, key).not.toMatch(/[ыэъё]/i);
      expect(text, key).toMatch(/[іїєґ]/i);
    }
  });
});
