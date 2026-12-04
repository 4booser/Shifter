import { describe, expect, it } from 'vitest';

import { briefWordsShown, maskIf, maskMoney } from '@/lib/settings/mask';

/** The same expression the e2e eye walker looks for. */
const LEAK = /₴[  ]?\d|\d[  ]?₴/;

describe('sums in the brief, under the shut eye', () => {
  it('shutters every sum the server writes into a sentence', () => {
    const body =
      'В этом месяце 2 смены, 15 ч и 3 226 ₴. До цели 32 000 ₴ осталось 28 774 ₴ (10%). Ближайшие деньги через 2 дн.: около 6 070 ₴.';
    const masked = maskMoney(body);

    expect(masked).not.toMatch(LEAK);
    expect(masked).toBe(
      'В этом месяце 2 смены, 15 ч и ₴•••. До цели ₴••• осталось ₴••• (10%). Ближайшие деньги через 2 дн.: около ₴•••.',
    );
  });

  it('shutters a three-letter mark of the person\'s own written before the figure', () => {
    expect(maskMoney('Заработано USD1 234,00 за неделю', 'USD')).toBe('Заработано USD••• за неделю');
    expect(maskIf(true, 'USD 980', 'USD')).toBe('USD•••');
    // A code after a sum is still read as the code of that sum.
    expect(maskMoney('Krakow — 240,50 PLN', 'USD')).toBe('Krakow — ••• PLN');
  });

  it('knows a no-break space, a fraction, a minus and the mark in front', () => {
    expect(maskMoney('1 575 ₴')).toBe('₴•••');
    expect(maskMoney('= 87,50 ₴ сверх смены')).toBe('= ₴••• сверх смены');
    expect(maskMoney('−1 200 ₴ к прошлому')).toBe('₴••• к прошлому');
    expect(maskMoney('₴12 400 за месяц')).toBe('₴••• за месяц');
  });

  it('shutters a sum in a currency of its own and keeps its code', () => {
    expect(maskMoney('По местам: Almaty — 16 000 KZT, Krakow — 240,50 PLN.')).toBe(
      'По местам: Almaty — ••• KZT, Krakow — ••• PLN.',
    );
    expect(maskMoney('Цель ₴45 000 уже взята')).toBe('Цель ₴••• уже взята');
  });

  it("shutters the person's own mark where the brief was written in it", () => {
    expect(maskMoney('Ваш час стоит 187,50 zł', 'zł')).toBe('Ваш час стоит zł•••');
    expect(maskMoney('до цели $1,200 осталось', '$')).toBe('до цели $••• осталось');
  });

  it('leaves the counts and the percentages that are not money', () => {
    expect(maskMoney('2 смены, 15 ч, 10%')).toBe('2 смены, 15 ч, 10%');
  });

  it('touches nothing with the eye open', () => {
    expect(maskIf(false, '1 575 ₴')).toBe('1 575 ₴');
    expect(maskIf(true, '1 575 ₴')).toBe('₴•••');
    expect(maskIf(true, null)).toBeNull();
  });

  it("hides the model's words whole and shows ours masked", () => {
    expect(briefWordsShown(true, 'model')).toBe(false);
    expect(briefWordsShown(true, 'local')).toBe(true);
    expect(briefWordsShown(false, 'model')).toBe(true);
  });
});
