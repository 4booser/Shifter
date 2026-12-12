/// <reference types="node" />
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { UK } from '@/lib/i18n/uk';

const REPO = join(import.meta.dirname, '..', '..');
const read = (...path: string[]) => readFileSync(join(REPO, ...path), 'utf8');

/** The phrases the phone words a coded refusal with, read off its own table. */
const coded = (): Record<string, string> => {
  const api = read('mobile', 'src', 'lib', 'api.ts');
  const table = api.slice(api.indexOf('const CODED'), api.indexOf('};', api.indexOf('const CODED')));

  return Object.fromEntries(
    [...table.matchAll(/'([a-z]+(?:\.[a-z_]+)+)':\s*'([^']+)'/g)].map((match) => [match[1], match[2]]),
  );
};

/**
 * Every code a team refusal can carry — swaps, offers to cover, somebody who
 * has left, time off already answered — read off the server itself, so a
 * code added there without a phrase here fails this test instead of reaching
 * somebody's screen in English. A code is the second argument of an
 * exception or a refusal, or a constant named for one.
 */
const refusals = (): string[] => {
  // The server's list of codes, by the name its sources give each.
  const registry = new Map(
    [
      ...read('server', 'src', 'Application', 'Common', 'Exceptions', 'ErrorCodes.cs').matchAll(
        /const string (\w+) = "([a-z]+(?:\.[a-z_]+)+)"/g,
      ),
    ].map((match) => [match[1], match[2]]),
  );
  const named = (source: string, pattern: RegExp) =>
    [...source.matchAll(pattern)].map((match) => registry.get(match[1])).filter((code) => code !== undefined);

  const services = [
    'SwapService.cs',
    'CoverService.cs',
    'TeamService.cs',
    'RotaService.cs',
    'TeamAdminService.cs',
    'PlannerService.cs',
    'LeaveRules.cs',
  ];
  const codes = services.flatMap((file) => {
    const source = read('server', 'src', 'Application', 'Features', 'Teams', 'Services', file);

    return [
      ...[...source.matchAll(/,\s*"([a-z]+(?:\.[a-z]+)+)"\)/g)].map((match) => match[1]),
      ...[...source.matchAll(/Code\s*=\s*"([a-z]+(?:\.[a-z]+)+)"/g)].map((match) => match[1]),
      ...named(source, /ErrorCodes\.(\w+)/g),
    ];
  });

  // And the one the server gives any write that met another at the same moment.
  const middleware = read('server', 'src', 'Api', 'Middlewares', 'GlobalExceptionMiddleware.cs');
  const answered = [
    ...[...middleware.matchAll(/const string \w+ = "([a-z]+(?:\.[a-z]+)+)"/g)].map((match) => match[1]),
    ...named(middleware, /const string \w+ = ErrorCodes\.(\w+);/g),
  ];

  return [...new Set([...codes, ...answered])].sort();
};

describe('a refused answer reads in the person’s language', () => {
  it('finds the codes it checks', () => {
    expect(refusals()).toEqual(
      expect.arrayContaining([
        'swap.answered',
        'swap.worked',
        'swap.past',
        'swap.gone',
        'swap.busy',
        'cover.gone',
        'team.left',
        'leave.answered',
        'conflict.duplicate',
      ]),
    );
  });

  it.each(refusals())('words «%s» in Russian and in Ukrainian', (code) => {
    const phrase = coded()[code];

    expect(phrase).toBeTruthy();
    expect(UK).toHaveProperty([phrase]);
  });
});
