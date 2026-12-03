import { describe, expect, it } from 'vitest';

import { answerable } from '@/lib/calendar/swaps';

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
