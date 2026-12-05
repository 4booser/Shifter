/// <reference types="node" />
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { REPORT_REASONS, hiddenAnyway, reportRequest } from '@/lib/gigs';
import { UK } from '@/lib/i18n/uk';

describe('a complaint about a listing', () => {
  it('goes to the complaints with its reason, its words and whether to hide the poster', () => {
    expect(reportRequest(42, 'fraud', '  Просят деньги вперёд ', true)).toEqual({
      path: '/shifter/v1/gigs/reports',
      body: { kind: 'gig', id: 42, reason: 'fraud', text: 'Просят деньги вперёд', block: true },
    });
  });

  it('sends no empty words', () => {
    expect(reportRequest(42, 'other', '   ', false)?.body.text).toBeNull();
  });

  it('is only the hiding when no reason is given, and nothing at all when neither is', () => {
    expect(reportRequest(42, null, 'ignored', true)).toEqual({
      path: '/shifter/v1/gigs/blocks',
      body: { kind: 'gig', id: 42 },
    });
    expect(reportRequest(42, null, '', false)).toBeNull();
  });

  it('chooses from the reasons the server takes, each said in Ukrainian too', () => {
    const server = readFileSync(
      join(import.meta.dirname, '..', '..', 'server', 'src', 'Application', 'Features', 'Gigs', 'GigModeration.cs'),
      'utf8',
    );

    for (const reason of REPORT_REASONS) {
      expect(server).toContain(`"${reason.id}" =>`);
      expect(UK[reason.label]).toBeTruthy();
    }
  });
});

describe('a complaint made twice', () => {
  it('still counts the poster as hidden when hiding was asked for', () => {
    expect(hiddenAnyway('gig.reported', true)).toBe(true);
    expect(hiddenAnyway('gig.reported', false)).toBe(false);
    expect(hiddenAnyway(null, true)).toBe(false);
  });
});
