import { describe, expect, it } from 'vitest';

import { holdInvite, inviteCode, inviteRedirect, takeInvite } from '@/lib/invite-link';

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

describe('an invite link the system opens the app with', () => {
  it.each([
    'https://shifter.ink/join?code=abcd23',
    'https://www.shifter.ink/join?code=ABCD23',
    'https://shifter.ink/join/?code=ABCD23#top',
    'shifter://join?code=ABCD23',
    '/join?code=ABCD23',
  ])('%s opens the rota tab with the door open, for somebody signed in', (link) => {
    expect(inviteRedirect(link, true)).toBe('/schedule?join=ABCD23');
    expect(takeInvite()).toBeNull();
  });

  it('opens the rota tab, which asks to sign in first, and keeps the code for after', () => {
    expect(inviteRedirect('https://shifter.ink/join?code=ABCD23', false)).toBe('/schedule');
    expect(takeInvite()).toBe('ABCD23');
  });

  it('opens the rota tab without a door for a link that lost its code', () => {
    expect(inviteRedirect('https://shifter.ink/join?code=AB', true)).toBe('/schedule');
    expect(inviteRedirect('https://shifter.ink/join', false)).toBe('/schedule');
    expect(takeInvite()).toBeNull();
  });

  it.each([
    'https://shifter.ink/joined',
    'https://shifter.ink/g/abc',
    'https://shifter.ink/r/abc',
    'https://shifter.ink/reset?token=x',
    'shifter://day/2026-12-02',
    '/schedule',
  ])('leaves %s alone', (link) => {
    expect(inviteRedirect(link, true)).toBeNull();
  });
});
