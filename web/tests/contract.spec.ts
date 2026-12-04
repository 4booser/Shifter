import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { CONTRACT_BYTES, CONTRACT_CHARACTERS, contractToSend } from '@/lib/contract';

/** What the request weighs with this text in it, as the client writes it. */
const requestBytes = (text: string): number =>
  new TextEncoder().encode(JSON.stringify({ text })).length;

/** What the route takes; see ContractController. */
const ROUTE_BYTES = 450_000;

describe('the part of a pasted contract that is sent', () => {
  it('is all of it when it is no longer than is read', () => {
    const text = 'Работник получает ставку за час.\n'.repeat(100);

    expect(contractToSend(text)).toBe(text);
    expect(contractToSend('')).toBe('');
  });

  it('is the first two hundred thousand characters of a longer one', () => {
    const text = 'договор '.repeat(40_000);
    const sent = contractToSend(text);

    expect(text.length).toBeGreaterThan(CONTRACT_CHARACTERS);
    expect(sent).toBe(text.slice(0, CONTRACT_CHARACTERS));
    expect(requestBytes(sent)).toBeLessThanOrEqual(ROUTE_BYTES);
  });

  it('fits the request whatever the text is written in', () => {
    const heavy = [
      // Three bytes a letter.
      'ხელშეკრულება '.repeat(20_000),
      '合同'.repeat(120_000),
      // Line breaks and quotes are written as two bytes each.
      '«"»\n'.repeat(60_000),
      // And what should not be in a contract at all is written as six.
      '\u0001'.repeat(250_000),
    ];

    for (const text of heavy) {
      const sent = contractToSend(text);

      expect(sent.length).toBeGreaterThan(0);
      expect(sent.length).toBeLessThanOrEqual(CONTRACT_CHARACTERS);
      expect(text.startsWith(sent)).toBe(true);
      expect(requestBytes(sent)).toBeLessThanOrEqual(ROUTE_BYTES);
    }
  });

  it('keeps as much as fits rather than a round number', () => {
    const sent = contractToSend('合'.repeat(250_000));

    expect(sent.length).toBe(Math.floor(CONTRACT_BYTES / 3));
  });

  it('is what the screen sends', () => {
    const screen = readFileSync(join(import.meta.dirname, '..', 'src', 'app', 'contract', 'page.tsx'), 'utf8');

    expect(screen).toContain('body: { text: contractToSend(text) }');
    expect(screen).not.toContain('body: { text }');
  });

  it('never ends on half a character', () => {
    // Each of these is two units long.
    const pairs = '📄'.repeat(120_000);
    const sent = contractToSend(`я${pairs}`);

    expect(sent.length).toBeLessThanOrEqual(CONTRACT_CHARACTERS);
    expect(sent.length % 2).toBe(1);
    expect(sent.endsWith('📄')).toBe(true);
    expect(requestBytes(sent)).toBeLessThanOrEqual(ROUTE_BYTES);
  });
});
