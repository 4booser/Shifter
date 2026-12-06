import { beforeEach, describe, expect, it, vi } from 'vitest';

/** Every request for the day page, as it leaves the app, and what the server answers it with. */
const wire = vi.hoisted(() => ({
  sent: [] as string[],
  answer: (): Promise<unknown> => Promise.resolve({ blocks: [], facts: null }),
}));

vi.mock('@/lib/api', () => ({
  api: (path: string) => {
    wire.sent.push(path);

    return wire.answer();
  },
}));
vi.mock('@/lib/i18n', () => ({ useLang: { getState: () => ({ lang: 'ua' }) } }));

import { assistant } from '@/lib/assistant';

const facts = {
  monthEarned: 1600,
  projectedMonth: 4000,
  bestDayAmount: 1600,
  bestDayDate: '06.12',
  daysToPayday: 4,
  goal: null,
};

const blocks = [{ kind: 'today', emoji: '🌤️', title: 'Сьогодні', lines: [] }];

// A day of its own for each case, so what one case shared is not handed to the next.
let day = 0;
const today = () => `2026-12-${String((day += 1)).padStart(2, '0')}`;

beforeEach(() => {
  wire.sent.length = 0;
  wire.answer = () => Promise.resolve({ blocks, facts });
});

describe('the card and the chart under it read the day page once', () => {
  it('asks for the blocks with the facts beside them, in the app’s language', async () => {
    const date = today();

    await assistant.page(date);

    expect(wire.sent).toEqual([`/shifter/v1/brief/blocks?date=${date}&lang=ua&with=facts`]);
  });

  it('answers the second to ask with the first one’s request', async () => {
    const date = today();

    const [card, chart] = await Promise.all([assistant.page(date), assistant.page(date)]);

    expect(wire.sent).toHaveLength(1);
    expect(card.blocks).toEqual(blocks);
    expect(chart.facts).toEqual(facts);
  });

  it('reads the blocks alone from a server that sends nothing else', async () => {
    wire.answer = () => Promise.resolve(blocks);

    const page = await assistant.page(today());

    expect(page).toEqual({ blocks, facts: null });
  });

  it('keeps nothing once it has answered, so the next screen asks afresh', async () => {
    const date = today();

    await assistant.page(date);
    await assistant.page(date);

    expect(wire.sent).toHaveLength(2);
  });

  it('asks again after a request that failed', async () => {
    const date = today();

    wire.answer = () => Promise.reject(new Error('offline'));

    await expect(assistant.page(date)).rejects.toThrow('offline');

    wire.answer = () => Promise.resolve({ blocks, facts });

    await expect(assistant.page(date)).resolves.toEqual({ blocks, facts });
    expect(wire.sent).toHaveLength(2);
  });
});
