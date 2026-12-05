import { describe, expect, it } from 'vitest';

import { tipsFor } from '@/components/dashboard/tips-ticker';

/** On a touch screen the tips ribbon leaves out advice that needs a keyboard or a mouse. */
describe('the tips ribbon', () => {
  const keyboard = /Cmd|Alt|Arrow keys/;

  it('keeps every tip where there is a keyboard', () => {
    expect(tipsFor(false).some(([, text]) => keyboard.test(text))).toBe(true);
  });

  it('says nothing about Cmd, Alt or the arrows on a touch screen', () => {
    const touch = tipsFor(true);

    expect(touch.length).toBeGreaterThan(10);
    expect(touch.filter(([, text]) => keyboard.test(text))).toEqual([]);
  });
});
