import { readdirSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';

import { describe, expect, it } from 'vitest';

/*
 * Every address the clients write down is one the server describes.
 *
 * The routes come from shared/api/openapi.json, which scripts/openapi.sh
 * reads off the compiled server and CI holds to it. The addresses come from
 * the source of the web, the phone and shared/: each string that starts with
 * /shifter/v1, with the constants it is built from filled in. The phone once
 * renewed its session at an address the server never had, and every test was
 * green; this is the check that would have been red.
 */

const root = join(__dirname, '..', '..');

/** A piece of an address the source leaves to run time: an id, a date, a query. */
const HOLE = '\u0000';

type Route = string[];

function routes(): Route[] {
  const document = JSON.parse(readFileSync(join(root, 'shared', 'api', 'openapi.json'), 'utf8')) as {
    paths: Record<string, unknown>;
  };

  return Object.keys(document.paths).map((path) => path.split('/'));
}

function sources(dir: string): string[] {
  return readdirSync(dir, { recursive: true, withFileTypes: true })
    .filter((entry) => entry.isFile() && /\.tsx?$/.test(entry.name) && !entry.parentPath.includes('node_modules'))
    .map((entry) => join(entry.parentPath, entry.name));
}

const CONSTANT = /(export\s+)?const\s+([A-Za-z_$][\w$]*)\s*(?::[^=]+)?=\s*(['"`])(\/shifter\/v1[^'"`\n]*)\3/g;

/** `const AUTH = AUTH_BASE;`: another name for an address already known. */
const ALIAS = /(export\s+)?const\s+([A-Za-z_$][\w$]*)\s*=\s*([A-Za-z_$][\w$]*)\s*;/g;

/** Constants holding an address, per file, and those exported for other files to build on. */
function constants(files: Map<string, string>): { local: Map<string, Map<string, string>>; exported: Map<string, string> } {
  const local = new Map<string, Map<string, string>>();
  const exported = new Map<string, string>();

  for (const [file, text] of files) {
    const own = new Map<string, string>();

    for (const [, isExported, name, , value] of text.matchAll(CONSTANT)) {
      own.set(name, value);
      if (isExported) exported.set(name, value);
    }

    local.set(file, own);
  }

  // Aliases after every file's own constants, so an alias of an exported one
  // finds it whichever file was read first.
  for (const [file, text] of files) {
    const own = local.get(file)!;

    for (const [, isExported, name, other] of text.matchAll(ALIAS)) {
      const value = own.get(other) ?? exported.get(other);

      if (value === undefined) continue;

      own.set(name, value);
      if (isExported) exported.set(name, value);
    }
  }

  return { local, exported };
}

interface Address {
  /** Where it was written, for the failure message. */
  at: string;
  /** The address with HOLE where the source fills something in, and without its query. */
  path: string;
  /** Written as the start of longer addresses: a constant others are built on, the left side of a +, or what a path is tested to start with. */
  prefix: boolean;
}

/** The addresses one file writes down. */
function addresses(file: string, text: string, known: (name: string) => string | undefined): Address[] {
  // A template that starts from a known constant starts from its value.
  const filled = text.replace(/`\$\{([A-Za-z_$][\w$]*)\}/g, (whole, name: string) => {
    const value = known(name);

    return value === undefined ? whole : `\`${value}`;
  });

  const found: Address[] = [];
  // A template may put the server's origin in front: `${API_BASE}/shifter/v1/…`.
  const literal = /(['"])(\/shifter\/v1(?:(?!\1)[^\\\n]|\\.)*)\1|`(?:\$\{[^}]*\})?(\/shifter\/v1(?:[^`\\$]|\\.|\$(?!\{)|\$\{[^}]*\})*)`/g;

  for (const match of filled.matchAll(literal)) {
    const raw = (match[2] ?? match[3]).replace(/\$\{[^}]*\}/g, HOLE);
    const before = filled.slice(Math.max(0, match.index - 80), match.index);
    const after = filled.slice(match.index + match[0].length);
    const line = filled.slice(0, match.index).split('\n').length;

    found.push({
      at: `${file}:${line}`,
      path: raw.split(/[?#]/)[0],
      prefix:
        /^\s*\+/.test(after) ||
        /const\s+[A-Za-z_$][\w$]*\s*(?::[^=]+)?=\s*$/.test(before) ||
        /\.startsWith\(\s*$/.test(before),
    });
  }

  return found;
}

/** Whether some route on the server could be the address. */
function answered(address: Address, known: Route[]): boolean {
  const written = address.path.split('/');
  // Whatever the source fills in at the very end may run on for more
  // segments, or carry the query.
  const open = address.prefix || written[written.length - 1].endsWith(HOLE);

  return known.some((route) => {
    if (route.length < written.length) return false;
    if (route.length > written.length && !open) return false;

    return written.every((segment, i) => {
      const declared = route[i];

      if (segment.includes(HOLE) || declared.includes('{')) {
        // A hole fills a segment, or the end of one; a parameter on the
        // server takes anything. Only the fixed text before a hole is held.
        if (declared.includes('{')) return true;

        return declared.startsWith(segment.split(HOLE)[0]);
      }

      if (i === written.length - 1 && address.prefix) return declared.startsWith(segment);

      return declared === segment;
    });
  });
}

describe('the addresses the clients call', () => {
  const known = routes();

  it('are all routes the server describes', () => {
    const files = new Map<string, string>();

    for (const dir of ['web/src', 'mobile/src', 'shared']) {
      for (const file of sources(join(root, dir))) {
        // The specs of shared/ write wrong addresses on purpose, to show what
        // a check refuses; no client sends them.
        if (relative(root, file).startsWith(join('shared', 'tests'))) continue;

        files.set(relative(root, file), readFileSync(file, 'utf8'));
      }
    }

    const { local, exported } = constants(files);
    const unknown: string[] = [];
    let seen = 0;

    for (const [file, text] of files) {
      const own = local.get(file)!;

      for (const address of addresses(file, text, (name) => own.get(name) ?? exported.get(name))) {
        seen += 1;
        if (!answered(address, known)) unknown.push(`${address.at} ${address.path.replaceAll(HOLE, '…')}`);
      }
    }

    // A scan that found nothing would pass whatever the clients did.
    expect(seen).toBeGreaterThan(100);
    expect(unknown).toEqual([]);
  });

  it('catches an address the server never had', () => {
    const check = (text: string) =>
      addresses('example.ts', text, (name) => (name === 'BASE' ? '/shifter/v1/auth' : undefined)).map((address) =>
        answered(address, known),
      );

    // The renewal the phone once asked for, and the one the server has.
    expect(check("post('/shifter/v1/auth/token/refresh')")).toEqual([false]);
    expect(check('post(`${BASE}/token/refresh`)')).toEqual([false]);
    expect(check('post(`${BASE}/refresh`)')).toEqual([true]);
    expect(check("blob('/shifter/v1/papers/takeout.zip')")).toEqual([false]);
    // Filled in at run time, with a query, and built on with +.
    expect(check('get(`/shifter/v1/days/${date}/history`)')).toEqual([true]);
    expect(check('get(`/shifter/v1/days/${date}/nothing`)')).toEqual([false]);
    expect(check('get(`/shifter/v1/rhythm/rest?from=${from}`)')).toEqual([true]);
    expect(check("del('/shifter/v1/rosters/' + id)")).toEqual([true]);
    // With the server's origin in front.
    expect(check('fetch(`${API_BASE}/shifter/v1/auth/token/refresh`)')).toEqual([false]);
    expect(check('fetch(`${API_BASE}/shifter/v1/auth/refresh`)')).toEqual([true]);
  });

  it('reads addresses built on another name for a constant, or on one with a hole in it', () => {
    const files = new Map([
      ['a.ts', "export const ROOT = '/shifter/v1/auth';"],
      ['b.ts', 'const AUTH = ROOT;\nget(`${AUTH}/token/refresh`);'],
      ['c.ts', 'const base = `/shifter/v1/teams/${id}`;\nget(`${base}/nothing`);\nget(`${base}/members`);'],
    ]);
    const { local, exported } = constants(files);
    const read = (file: string) =>
      addresses(file, files.get(file)!, (name) => local.get(file)!.get(name) ?? exported.get(name))
        .filter((address) => !address.prefix)
        .map((address) => answered(address, known));

    expect(read('b.ts')).toEqual([false]);
    expect(read('c.ts')).toEqual([false, true]);
  });
});
