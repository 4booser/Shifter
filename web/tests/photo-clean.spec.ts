import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { LONG_SIDE, PhotoConsentNeeded, PhotoUnreadable, cleanPhoto, fitWithin, postPhoto } from '@/lib/import/photo';

/**
 * The photo that leaves for the reader is drawn again, not forwarded. What
 * the browser's canvas writes is covered by the e2e spec, which runs a real
 * one; this pins the sizes, the format and what is done with the answer.
 */
describe('a photo, cleaned before it is sent', () => {
  it('keeps the long side within the limit and the shape as it was', () => {
    expect(fitWithin(4032, 3024)).toEqual({ width: LONG_SIDE, height: 1200 });
    expect(fitWithin(3024, 4032)).toEqual({ width: 1200, height: LONG_SIDE });
    expect(fitWithin(800, 600)).toEqual({ width: 800, height: 600 });
    expect(fitWithin(1, 1)).toEqual({ width: 1, height: 1 });
  });

  describe('drawn on a canvas', () => {
    const drawn: { width: number; height: number; type: string | null } = { width: 0, height: 0, type: null };
    const closed = vi.fn();

    beforeEach(() => {
      closed.mockReset();
      vi.stubGlobal(
        'createImageBitmap',
        vi.fn(async () => ({ width: 4000, height: 3000, close: closed })),
      );
      vi.stubGlobal('document', {
        createElement: () => {
          const canvas = {
            width: 0,
            height: 0,
            getContext: () => ({ fillStyle: '', fillRect: () => undefined, drawImage: () => undefined }),
            toBlob: (done: (blob: Blob | null) => void, type: string) => {
              drawn.width = canvas.width;
              drawn.height = canvas.height;
              drawn.type = type;
              done(new Blob([new Uint8Array([0xff, 0xd8, 0xff, 0xd9])], { type }));
            },
          };

          return canvas;
        },
      });
    });

    afterEach(() => vi.unstubAllGlobals());

    it('comes out a JPEG no longer than the limit, upright, with the bitmap let go', async () => {
      const blob = await cleanPhoto(new Blob([new Uint8Array([1, 2, 3])], { type: 'image/png' }));

      expect(blob.type).toBe('image/jpeg');
      expect(drawn).toEqual({ width: 1600, height: 1200, type: 'image/jpeg' });
      expect(createImageBitmap).toHaveBeenCalledWith(expect.any(Blob), { imageOrientation: 'from-image' });
      expect(closed).toHaveBeenCalledOnce();
    });

    it('draws the picture all the same where the browser does not know the option', async () => {
      const opened = vi.fn(async (_file: Blob, options?: ImageBitmapOptions) => {
        if (options !== undefined) throw new TypeError('unknown option');

        return { width: 800, height: 600, close: closed };
      });

      vi.stubGlobal('createImageBitmap', opened);

      const blob = await cleanPhoto(new Blob([new Uint8Array([1])]));

      expect(blob.type).toBe('image/jpeg');
      expect(drawn).toEqual({ width: 800, height: 600, type: 'image/jpeg' });
      expect(opened).toHaveBeenCalledTimes(2);
    });

    it('sends the cleaned picture under a .jpg name, and asks where the server wants consent', async () => {
      const sent: FormData[] = [];

      vi.stubGlobal('localStorage', { getItem: () => null });
      vi.stubGlobal(
        'fetch',
        vi.fn(async (_path: string, init: RequestInit) => {
          sent.push(init.body as FormData);

          return new Response(JSON.stringify({ status: 409, code: 'consent.photo', message: 'no' }), { status: 409 });
        }),
      );

      await expect(postPhoto('/shifter/v1/import/receipt', new Blob([new Uint8Array([9])]), { today: 'x' })).rejects.toBeInstanceOf(
        PhotoConsentNeeded,
      );

      const photo = sent[0].get('photo') as File;

      expect(photo.name).toBe('photo.jpg');
      expect(photo.type).toBe('image/jpeg');
      expect(sent[0].get('today')).toBe('x');
    });

    it('hands any other refusal back as it came', async () => {
      vi.stubGlobal('localStorage', { getItem: () => null });
      vi.stubGlobal('fetch', vi.fn(async () => new Response('{"code":"other"}', { status: 409 })));

      const response = await postPhoto('/x', new Blob([new Uint8Array([9])]));

      expect(response.status).toBe(409);
    });
  });

  it('sends nothing when the file does not open as a picture', async () => {
    const fetched = vi.fn();

    vi.stubGlobal('fetch', fetched);
    vi.stubGlobal(
      'createImageBitmap',
      vi.fn(async () => {
        throw new Error('not an image');
      }),
    );

    await expect(postPhoto('/x', new Blob(['text']))).rejects.toBeInstanceOf(PhotoUnreadable);
    expect(fetched).not.toHaveBeenCalled();

    vi.unstubAllGlobals();
  });
});
