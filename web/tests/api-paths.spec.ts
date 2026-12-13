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
 *
 * Where the source says how the address is asked — the first argument of the
 * clients' own api(), of fetch, or the path of a queued write beside its
 * method — the route must also take that method: a write sent as a read, or
 * a save sent as PATCH to a route that takes PUT, is refused all the same.
 */

const root = join(__dirname, '..', '..');

/** A piece of an address the source leaves to run time: an id, a date, a query. */
const HOLE = '\u0000';

interface Route {
  segments: string[];
  /** In capitals, as a request line has them. */
  methods: Set<string>;
}

function routes(): Route[] {
  const document = JSON.parse(readFileSync(join(root, 'shared', 'api', 'openapi.json'), 'utf8')) as {
    paths: Record<string, Record<string, unknown>>;
  };

  return Object.entries(document.paths).map(([path, operations]) => ({
    segments: path.split('/'),
    methods: new Set(Object.keys(operations).map((method) => method.toUpperCase())),
  }));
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
  /** How it is asked, where the source says so plainly; undefined where it is left to run time or to a caller. */
  method?: string;
}

/** Where the string, template or comment that starts at i ends: the index after it. */
function skipQuoted(text: string, i: number): number {
  const quote = text[i];

  for (let j = i + 1; j < text.length; j++) {
    if (text[j] === '\\') j++;
    else if (quote === '`' && text[j] === '$' && text[j + 1] === '{') j = closing(text, j + 1);
    else if (text[j] === quote) return j + 1;
  }

  return text.length;
}

/** The index of the bracket that closes the one at open, strings and templates stepped over. */
function closing(text: string, open: number): number {
  let depth = 0;

  for (let i = open; i < text.length; i++) {
    const c = text[i];

    if (c === "'" || c === '"' || c === '`') {
      i = skipQuoted(text, i) - 1;
    } else if (c === '(' || c === '[' || c === '{') {
      depth++;
    } else if (c === ')' || c === ']' || c === '}') {
      depth--;
      if (depth === 0) return i;
    }
  }

  return text.length;
}

/** Where the argument or property value that starts at i ends: the first comma or closing bracket at its own depth. */
function valueEnd(text: string, i: number): number {
  for (let j = i; j < text.length; j++) {
    const c = text[j];

    if (c === "'" || c === '"' || c === '`') j = skipQuoted(text, j) - 1;
    else if (c === '(' || c === '[' || c === '{') j = closing(text, j);
    else if (c === ',' || c === ')' || c === ']' || c === '}') return j;
  }

  return text.length;
}

/** The members of an object literal, as written: `method: 'PUT'`, `body`, `...rest`. */
function members(text: string, open: number): string[] {
  const end = closing(text, open);
  const found: string[] = [];

  for (let i = open + 1; i < end; ) {
    const stop = Math.min(valueEnd(text, i), end);
    const member = text.slice(i, stop).trim();

    if (member !== '') found.push(member);
    i = stop + 1;
  }

  return found;
}

/**
 * What the members of an object literal say about the method: the one it
 * names, POST where it carries a body and the caller turns that into a POST,
 * or undefined where a spread or a worked-out value leaves it open.
 */
function methodIn(written: string[], bodyMeansPost: boolean, otherwise: string | undefined): string | undefined {
  let method: string | undefined;
  let body = false;

  for (const member of written) {
    if (member.startsWith('...')) return undefined;

    const named = /^method\s*:\s*(['"])([A-Za-z]+)\1(\s+as\s+const)?$/.exec(member);

    if (named) method = named[2].toUpperCase();
    else if (/^method\b/.test(member)) return undefined;
    else if (/^(body|rawBody)\b/.test(member)) body = true;
  }

  return method ?? (body && bodyMeansPost ? 'POST' : otherwise);
}

/** The clients' calls whose first argument is an address, and what each asks by default. */
const CALLERS: Record<string, { otherwise: string; bodyMeansPost: boolean; always?: boolean }> = {
  // web/src/lib/api/http.ts and mobile/src/lib/api.ts: POST with a body, GET without.
  api: { otherwise: 'GET', bodyMeansPost: true },
  // The phone's api handed to a helper as a parameter.
  call: { otherwise: 'GET', bodyMeansPost: true },
  fetch: { otherwise: 'GET', bodyMeansPost: false },
  apiBlob: { otherwise: 'GET', bodyMeansPost: false },
  // A file sent: always POST.
  upload: { otherwise: 'POST', bodyMeansPost: false, always: true },
  postPhoto: { otherwise: 'POST', bodyMeansPost: false, always: true },
};

/** The name called just before the bracket at open, past any type arguments: `api<{ days: Day[] }>(`. */
function callee(text: string, open: number): string | undefined {
  let i = open - 1;

  while (i >= 0 && /\s/.test(text[i])) i--;

  if (text[i] === '>') {
    let depth = 0;

    for (; i >= 0; i--) {
      if (text[i] === '>' && text[i - 1] !== '=') depth++;
      else if (text[i] === '<') depth--;
      if (depth === 0) break;
    }

    i--;
  }

  const name = /([A-Za-z_$][\w$]*)$/.exec(text.slice(Math.max(0, i - 40), i + 1));

  return name?.[1];
}

/** The method an address at [start, end) is asked with, where the source around it says. */
function methodAt(text: string, start: number, end: number): string | undefined {
  const before = text.slice(0, start).trimEnd();

  // The first argument of a call.
  if (before.endsWith('(')) {
    const caller = CALLERS[callee(text, before.length - 1) ?? ''];

    if (caller === undefined) return undefined;
    if (caller.always) return caller.otherwise;

    const argumentEnd = valueEnd(text, end);

    if (text[argumentEnd] === ')') return caller.otherwise;
    if (text[argumentEnd] !== ',') return undefined;

    const next = text.slice(argumentEnd + 1).search(/\S/) + argumentEnd + 1;

    if (text[next] === ')') return caller.otherwise;
    if (text[next] !== '{') return undefined;

    return methodIn(members(text, next), caller.bodyMeansPost, caller.otherwise);
  }

  // The path of a write queued for later, with its method beside it.
  if (/\bpath\s*:\s*$/.test(before)) {
    let depth = 0;

    for (let i = start - 1; i >= 0; i--) {
      if (text[i] === '}') depth++;
      else if (text[i] === '{') {
        if (depth === 0) return methodIn(members(text, i), false, undefined);
        depth--;
      }
    }
  }

  return undefined;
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
      method: methodAt(filled, match.index, match.index + match[0].length),
    });
  }

  return found;
}

/** Whether some route on the server could be the address. */
function answered(address: Address, known: Route[]): boolean {
  const written = address.path.split('/');
  // Whatever the source fills in at the very end may run on for more
  // segments, or carry the query. Not where the method is known: an id at
  // the end is the route's last segment, and a longer route taking that
  // method says nothing about the shorter one.
  const open = address.prefix || (address.method === undefined && written[written.length - 1].endsWith(HOLE));

  return known.some(({ segments: route, methods }) => {
    if (route.length < written.length) return false;
    if (route.length > written.length && !open) return false;
    if (address.method !== undefined && !methods.has(address.method)) return false;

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
    let asked = 0;

    for (const [file, text] of files) {
      const own = local.get(file)!;

      for (const address of addresses(file, text, (name) => own.get(name) ?? exported.get(name))) {
        seen += 1;
        if (address.method !== undefined) asked += 1;
        if (!answered(address, known)) {
          unknown.push(`${address.at} ${address.method ?? ''} ${address.path.replaceAll(HOLE, '…')}`.replace('  ', ' '));
        }
      }
    }

    // A scan that found nothing would pass whatever the clients did, and one
    // that read no methods would hold the addresses alone.
    expect(seen).toBeGreaterThan(100);
    expect(asked).toBeGreaterThan(100);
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
    expect(check("fetch(`${API_BASE}/shifter/v1/auth/token/refresh`, { method: 'POST' })")).toEqual([false]);
    expect(check("fetch(`${API_BASE}/shifter/v1/auth/refresh`, { method: 'POST' })")).toEqual([true]);
  });

  it('holds the method a call asks with', () => {
    const check = (text: string) => addresses('example.ts', text, () => undefined).map((address) => answered(address, known));
    const method = (text: string) => addresses('example.ts', text, () => undefined).map((address) => address.method);

    // Renewal takes POST only: asked without a body it is a GET, and refused.
    expect(check("api('/shifter/v1/auth/refresh')")).toEqual([false]);
    expect(check("api('/shifter/v1/auth/refresh', { body: { refresh_token } })")).toEqual([true]);
    expect(check("api<AuthResponse>(\n  '/shifter/v1/auth/refresh',\n  { method: 'POST' },\n)")).toEqual([true]);
    // A roster is saved with PUT and removed with DELETE, never patched.
    expect(check("api(`/shifter/v1/rosters/${id}`, { method: 'PUT', body: roster })")).toEqual([true]);
    expect(check("api(`/shifter/v1/rosters/${id}`, { method: 'PATCH', body: roster })")).toEqual([false]);
    expect(check("api('/shifter/v1/rosters/' + id, { method: 'DELETE' })")).toEqual([true]);
    // An id at the end fills that one segment: a route under it taking the
    // method does not answer for the route itself.
    expect(check("api(`/shifter/v1/days/${date}`, { method: 'PUT', body })")).toEqual([true]);
    expect(check("api(`/shifter/v1/teams/${id}`, { method: 'PATCH', body })")).toEqual([false]);
    expect(check("api(`/shifter/v1/rosters/${id}`, { method: 'POST', body })")).toEqual([false]);
    // A queued write names its method beside its path.
    expect(check("queue({ method: 'PUT', path: `/shifter/v1/days/${key}`, body })")).toEqual([true]);
    expect(check("queue({ path: `/shifter/v1/days/${key}`, method: 'PATCH', body })")).toEqual([false]);
    // Type arguments, a spread, a method worked out at run time, and a name that is not a client call.
    expect(method("api<{ days: Day[] }>('/shifter/v1/days', { method: 'PUT' })")).toEqual(['PUT']);
    expect(method("api('/shifter/v1/days', { ...options })")).toEqual([undefined]);
    expect(method("queue({ path: '/shifter/v1/events', method: 'POST' as const })")).toEqual(['POST']);
    expect(method("api('/shifter/v1/days', { method: put ? 'PUT' : 'POST' })")).toEqual([undefined]);
    expect(method("send('/shifter/v1/days')")).toEqual([undefined]);
    expect(method("upload('/shifter/v1/import/schedule', form)")).toEqual(['POST']);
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
