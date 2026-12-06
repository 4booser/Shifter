import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { AUTH_PATHS } from '@/lib/auth-session';

/*
 * The addresses the phone signs in, renews and signs out at, held to the ones
 * the server declares. The phone once renewed at an address the server never
 * had, and every session there ended a quarter of an hour after it began.
 */

/** The POST routes AuthController.cs declares, as full paths. */
function declared(): Set<string> {
  const source = readFileSync(
    join(import.meta.dirname, '..', '..', 'server', 'src', 'Api', 'Controllers', 'AuthController.cs'),
    'utf8',
  );
  const base = /\[Route\("([^"]+)"\)\]\s*(?:\[[^\]]+\]\s*)*public\s+(?:sealed\s+)?class/.exec(source)?.[1];

  expect(base, 'the controller names its base route').toBeDefined();

  const routes = new Set<string>();

  for (const [, attributes] of source.matchAll(/((?:\[[^\]]*\]\s*)+)public\s+async/g)) {
    if (!/\[HttpPost(?:\("[^"]*"\))?\]/.test(attributes)) continue;

    const route = /\[HttpPost\("([^"]+)"\)\]/.exec(attributes)?.[1] ?? /\[Route\("([^"]+)"\)\]/.exec(attributes)?.[1];

    if (route !== undefined) routes.add(`/${base}/${route}`);
  }

  return routes;
}

describe('the addresses the phone keeps its session at', () => {
  it('are all ones the server answers', () => {
    const routes = declared();

    for (const [name, path] of Object.entries(AUTH_PATHS)) {
      expect(routes, `${name}: ${path}`).toContain(path);
    }
  });
});
