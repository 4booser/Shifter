import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { LANDING_PATHS, landingScript, type LandingLang } from '../src/components/landing/paths';

/** Runs the landing's inline script against a pretend browser and says where it sent the visitor. */
function run(
  lang: LandingLang,
  { path = '/', session = false, stored, languages = ['en-GB'] }: { path?: string; session?: boolean; stored?: string; languages?: string[] },
) {
  const sent: string[] = [];
  const root = { lang: 'en' };
  const storage: Record<string, string> = {};

  if (session) storage['shifter.session'] = '{}';
  if (stored) storage['shifter.settings'] = JSON.stringify({ language: stored });

  new Function('location', 'localStorage', 'navigator', 'document', landingScript(lang))(
    { pathname: path, replace: (to: string) => sent.push(to) },
    { getItem: (key: string) => storage[key] ?? null },
    { languages, language: languages[0] },
    { documentElement: root },
  );

  return { sent, lang: root.lang };
}

describe('the script the landing runs before it is drawn', () => {
  it('sends a Ukrainian browser from / to /uk, and leaves the others', () => {
    expect(run('ru', { languages: ['uk-UA', 'ru'] }).sent).toEqual(['/uk']);
    expect(run('ru', { languages: ['ru-RU', 'uk'] }).sent).toEqual([]);
    expect(run('ru', { languages: ['en-GB'] }).sent).toEqual([]);
  });

  it('keeps a choice made on the switch over the browser', () => {
    expect(run('ru', { languages: ['uk-UA'], stored: 'ru' }).sent).toEqual([]);
    expect(run('ru', { languages: ['en-GB'], stored: 'uk' }).sent).toEqual(['/uk']);
    // The Ukrainian address is a choice already.
    expect(run('uk', { path: '/uk', languages: ['ru-RU'], stored: 'ru' }).sent).toEqual([]);
  });

  it('sends somebody signed in to their calendar and names the page’s language', () => {
    expect(run('uk', { path: '/uk', session: true })).toEqual({ sent: ['/dashboard'], lang: 'uk' });
    expect(run('ru', {}).lang).toBe('ru');
  });

  it('does nothing at an address that only borrowed the file', () => {
    // The server's fallback and the offline worker hand this page to
    // addresses it is not; a Ukrainian visitor at /stats stays at /stats.
    expect(run('ru', { path: '/stats', languages: ['uk-UA'] })).toEqual({ sent: [], lang: 'en' });
    expect(run('ru', { path: '/dashboard/', session: true }).sent).toEqual([]);
  });
});

describe('the app shell', () => {
  it('lets every landing address draw before the dictionary, by the same addresses', () => {
    // Written out in Boot to keep a module out of every page's script.
    const boot = readFileSync(join(__dirname, '../src/components/layout/boot.tsx'), 'utf8');

    for (const path of Object.values(LANDING_PATHS)) expect(boot).toContain(`path === '${path}'`);
  });
});
