import { describe, expect, it } from 'vitest';

import { actionsFor, codeState, placeChoices, TeamPerson } from '@/lib/team-admin';

const person = (over: Partial<TeamPerson>): TeamPerson => ({
  user_id: 2,
  display_name: 'Ліна',
  colour: '#6366F1',
  is_owner: false,
  is_manager: false,
  is_you: false,
  joined_at: '2026-12-01T10:00:00Z',
  can_remove: false,
  location_id: null,
  ...over,
});

describe('what a row of the member list offers', () => {
  it('lets the owner hand the team over and hand out the board to anybody else', () => {
    expect(actionsFor(person({ can_remove: true }), true)).toEqual({ remove: true, handOver: true, manager: true });
  });

  it('offers the owner nothing about themselves', () => {
    expect(actionsFor(person({ is_owner: true, is_you: true }), true)).toEqual({
      remove: false,
      handOver: false,
      manager: false,
    });
  });

  it('leaves taking somebody out to what the server said, and the rest to the owner', () => {
    expect(actionsFor(person({ can_remove: true }), false)).toEqual({ remove: true, handOver: false, manager: false });
    expect(actionsFor(person({ is_owner: true }), false)).toEqual({ remove: false, handOver: false, manager: false });
  });
});

describe('the code', () => {
  const now = new Date('2026-12-04T12:00:00Z');

  it('lets people in until it runs out', () => {
    expect(codeState('2026-12-10T12:00:00Z', now)?.open).toBe(true);
    expect(codeState('2026-12-04T11:59:00Z', now)?.open).toBe(false);
  });

  it('says nothing where the server said nothing', () => {
    expect(codeState(null, now)).toBeNull();
    expect(codeState(undefined, now)).toBeNull();
    expect(codeState('later', now)).toBeNull();
  });
});

describe('the places a team can be', () => {
  const places = [
    { id: 1, archived: false },
    { id: 2, archived: true },
    { id: 3, archived: true },
  ];

  it('offers the places in use and keeps the bound one even once put away', () => {
    expect(placeChoices(places, null).map((place) => place.id)).toEqual([1]);
    expect(placeChoices(places, 3).map((place) => place.id)).toEqual([1, 3]);
  });
});
