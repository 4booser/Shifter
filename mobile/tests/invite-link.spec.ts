import { describe, expect, it } from 'vitest';

import { holdInvite, inviteCode, takeInvite } from '@/lib/invite-link';

/*
 * shifter.ink/join?code=… opened in the app. The code is read the way the
 * site's /join page reads it, and one that is not a code is not typed into
 * the field on anybody's behalf.
 */

describe('the code an invite link carries', () => {
  it.each([
    ['ABCD23', 'ABCD23'],
    ['abcd23', 'ABCD23'],
    ['  k7m2pq ', 'K7M2PQ'],
    ['ABCD-1234', 'ABCD-1234'],
    [['QWERTY', 'OTHER1'], 'QWERTY'],
    ['ABCDEFGHJKMNPQRS', 'ABCDEFGHJKMN'],
  ])('%j is %j', (raw, code) => {
    expect(inviteCode(raw)).toBe(code);
  });

  it.each([undefined, null, '', 'AB', 'ABC', 'AB CD', 'ABCD<script>', '../../x', 7, {}])(
    '%j is none: a link cut short, or not a code at all',
    (raw) => {
      expect(inviteCode(raw)).toBeNull();
    },
  );
});

describe('an invite opened before anybody signed in', () => {
  it('waits for the sign-in and is taken once', () => {
    holdInvite('ABCD23');

    expect(takeInvite()).toBe('ABCD23');
    expect(takeInvite()).toBeNull();
  });

  it('is the latest one opened', () => {
    holdInvite('ABCD23');
    holdInvite('QWERTY');

    expect(takeInvite()).toBe('QWERTY');
  });
});
