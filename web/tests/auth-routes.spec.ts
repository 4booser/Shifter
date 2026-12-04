import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { AUTH_PATHS } from '@/lib/auth/session';

/*
 * The addresses both clients sign in, renew and sign out at, held to the ones
 * the server declares. The phone once renewed at an address the server never
 * had, and nothing noticed until every session there ended after a quarter
 * of an hour.
 */

/** The POST routes AuthController.cs declares, as full paths. */
function declared(): Set<string> {
  const source = readFileSync(join(__dirname, '../../server/src/Api/Controllers/AuthController.cs'), 'utf8');
  const base = /\[Route\("([^"]+)"\)\]\s*(?:\[[^\]]+\]\s*)*public\s+(?:sealed\s+)?class/.exec(source)?.[1];

  expect(base, 'the controller names its base route').toBeDefined();

  const routes = new Set<string>();
  // An action's attributes, up to its signature: a verb, and the route either
  // in the verb or beside it.
  const actions = source.matchAll(/((?:\[[^\]]*\]\s*)+)public\s+async/g);

  for (const [, attributes] of actions) {
    if (!/\[HttpPost(?:\("[^"]*"\))?\]/.test(attributes)) continue;

    const route = /\[HttpPost\("([^"]+)"\)\]/.exec(attributes)?.[1] ?? /\[Route\("([^"]+)"\)\]/.exec(attributes)?.[1];

    if (route !== undefined) routes.add(`/${base}/${route}`);
  }

  return routes;
}

describe('the addresses of a session', () => {
  it('are all ones the server answers', () => {
    const routes = declared();

    for (const [name, path] of Object.entries(AUTH_PATHS)) {
      expect(routes, `${name}: ${path}`).toContain(path);
    }
  });

  it('renew at the one address the server renews at', () => {
    expect(AUTH_PATHS.refresh).toBe('/shifter/v1/auth/refresh');
    expect(declared()).not.toContain('/shifter/v1/auth/token/refresh');
  });
});
