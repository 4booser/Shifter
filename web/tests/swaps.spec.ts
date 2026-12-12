import { describe, expect, it } from 'vitest';

import { answerable, linkedTeam, swapChoices } from '@/lib/calendar/swaps';

const swap = (id: number, status: string, proposer_date: string, target_date: string) => ({
  id,
  status,
  proposer_date,
  target_date,
});

const ids = (swaps: { id: number }[]) => swaps.map((row) => row.id);

describe('the swaps that can still be answered', () => {
  const today = '2031-06-10';

  it('keeps an offer whose days are both ahead', () => {
    expect(ids(answerable([swap(1, 'pending', '2031-06-12', '2031-06-14')], today))).toEqual([1]);
  });

  it('keeps an offer for today: the shift has not been worked until the day is over', () => {
    expect(ids(answerable([swap(1, 'pending', '2031-06-10', '2031-06-10')], today))).toEqual([1]);
  });

  it('drops an offer once the day being given has gone by', () => {
    expect(answerable([swap(1, 'pending', '2031-06-09', '2031-06-14')], today)).toEqual([]);
  });

  it('drops an offer once the day being taken has gone by', () => {
    expect(answerable([swap(1, 'pending', '2031-06-14', '2031-06-09')], today)).toEqual([]);
  });

  it('drops whatever has been answered, called off or withdrawn', () => {
    const rows = [
      swap(1, 'accepted', '2031-06-12', '2031-06-14'),
      swap(2, 'declined', '2031-06-12', '2031-06-14'),
      swap(3, 'cancelled', '2031-06-12', '2031-06-14'),
      swap(4, 'pending', '2031-06-12', '2031-06-14'),
    ];

    expect(ids(answerable(rows, today))).toEqual([4]);
  });

  it('counts the last day of a month as behind the first of the next', () => {
    expect(answerable([swap(1, 'pending', '2031-06-30', '2031-07-02')], '2031-07-01')).toEqual([]);
  });
});

describe('the shifts a new swap can be made of', () => {
  const today = '2031-06-10';
  const entry = (id: number, member_id: number, date: string, over: { worked?: boolean; in_swap?: boolean } = {}) => ({
    id,
    member_id,
    date,
    worked: false,
    ...over,
  });

  it('splits what is ahead into yours and the crew’s', () => {
    const { ours, others } = swapChoices([entry(1, 7, '2031-06-12'), entry(2, 8, '2031-06-13')], 7, today);

    expect(ids(ours)).toEqual([1]);
    expect(ids(others)).toEqual([2]);
  });

  it('leaves out a shift a pending swap already holds, on either side', () => {
    const { ours, others } = swapChoices(
      [
        entry(1, 7, '2031-06-12', { in_swap: true }),
        entry(2, 7, '2031-06-14'),
        entry(3, 8, '2031-06-13', { in_swap: true }),
        entry(4, 8, '2031-06-15', { in_swap: false }),
      ],
      7,
      today,
    );

    expect(ids(ours)).toEqual([2]);
    expect(ids(others)).toEqual([4]);
  });

  it('leaves out what is behind or already worked', () => {
    const { ours } = swapChoices([entry(1, 7, '2031-06-09'), entry(2, 7, '2031-06-11', { worked: true })], 7, today);

    expect(ours).toEqual([]);
  });

  it('offers everything ahead where the server does not say what is held', () => {
    expect(ids(swapChoices([entry(1, 8, '2031-06-12')], 7, today).others)).toEqual([1]);
  });
});

describe('the team a link opens the rota on', () => {
  const teams = [{ id: 3 }, { id: 12 }];

  it('is the one the push named, when the reader is in it', () => {
    expect(linkedTeam('?team=12', teams)).toBe(12);
  });

  it('is nobody’s for a team the reader is not in, or a link without one', () => {
    expect(linkedTeam('?team=99', teams)).toBeNull();
    expect(linkedTeam('', teams)).toBeNull();
    expect(linkedTeam('?team=12abc', teams)).toBeNull();
  });
});
