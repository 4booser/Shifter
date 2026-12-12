/// <reference types="node" />
import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

/*
 * The specs of shared/ run once, in shared/tests, against the files
 * themselves. What is left for this client to check is that its own names for
 * those files land on them: an alias missing from vitest.config.mts, or
 * pointing somewhere else than tsconfig.json does, would test one file and
 * ship another. Read from tsconfig.json, so an alias added there is checked
 * here without anybody remembering to.
 */
const HERE = path.resolve(import.meta.dirname, '..');

const { compilerOptions } = JSON.parse(readFileSync(path.join(HERE, 'tsconfig.json'), 'utf8')) as {
  compilerOptions: { paths: Record<string, string[]> };
};

const ALIASES = Object.entries(compilerOptions.paths)
  .filter(([, [target]]) => target.startsWith('../shared/'))
  .map(([alias, [target]]) => [alias, target] as const);

describe('the shared files, by this client’s names for them', () => {
  it('has names to check', () => {
    expect(ALIASES.length).toBeGreaterThan(15);
  });

  it.each(ALIASES)('%s is %s', async (alias, target) => {
    const file = path.join(HERE, `${target}.ts`);

    expect(await import(/* @vite-ignore */ alias)).toBe(await import(/* @vite-ignore */ file));
  });
});
