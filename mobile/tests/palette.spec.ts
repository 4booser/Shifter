import { beforeEach, describe, expect, it, vi } from 'vitest';

const sent: string[][] = [];
let refuse = false;

vi.mock('@/lib/account-api', () => ({
  accountApi: {
    get: async () => ({ colour_presets: ['#111111'] }),
    setColours: async (colours: string[]) => {
      sent.push(colours);
      if (refuse) throw new Error('offline');

      return { colours };
    },
  },
}));

const { usePalette } = await import('@/store/palette');

/** Lets the refused save's catch run. */
const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

/*
 * The saved colours live on the account. The phone used to keep a colour the
 * server refused and drop the error, so the row showed a swatch that was gone
 * at the next launch; the site took it back. Both take it back now.
 */
describe('the saved colours', () => {
  beforeEach(() => {
    sent.length = 0;
    refuse = false;
    usePalette.setState({ colours: ['#222222'], loaded: true });
  });

  it('keeps a colour the account took', async () => {
    usePalette.getState().save('#abcdef ');
    await settle();

    expect(sent).toEqual([['#ABCDEF', '#222222']]);
    expect(usePalette.getState().colours).toEqual(['#ABCDEF', '#222222']);
  });

  it('takes a colour back off the row when the save is refused', async () => {
    refuse = true;
    usePalette.getState().save('#abcdef');

    expect(usePalette.getState().colours).toEqual(['#ABCDEF', '#222222']);

    await settle();

    expect(usePalette.getState().colours).toEqual(['#222222']);
  });

  it('puts a forgotten colour back when the save is refused', async () => {
    refuse = true;
    usePalette.getState().forget('#222222');

    expect(usePalette.getState().colours).toEqual([]);

    await settle();

    expect(usePalette.getState().colours).toEqual(['#222222']);
  });
});
