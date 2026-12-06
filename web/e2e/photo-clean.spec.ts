import { expect, test } from '@playwright/test';

import { createShiftTemplate, openDashboard, registerUser, signIn } from './helpers';

// The site's service worker, once it has taken the page over, sends the page's
// requests itself, where page.route never sees them; whether it has taken over
// by the time a request goes is a race. Without it every request is the page's.
test.use({ serviceWorkers: 'block' });

/** What a camera writes after the start of a JPEG: an APP1 segment, «Exif\0\0», and a GPS tag in it. */
function withExif(jpeg: Buffer): Buffer {
  const payload = Buffer.concat([
    Buffer.from('Exif\0\0', 'latin1'),
    // A TIFF header and a made-up place: enough that a byte search would find it again.
    Buffer.from('MM\0*\0\0\0\x08', 'latin1'),
    Buffer.from('GPS 50.4501N 30.5234E iPhone 15 2026:11:28 21:14', 'latin1'),
  ]);
  const length = Buffer.alloc(2);

  length.writeUInt16BE(payload.length + 2);

  return Buffer.concat([jpeg.subarray(0, 2), Buffer.from([0xff, 0xe1]), length, payload, jpeg.subarray(2)]);
}

/** Width and height from the first start-of-frame marker. */
function frameSize(jpeg: Buffer): { width: number; height: number } | null {
  for (let at = 2; at < jpeg.length - 9; at += 1) {
    if (jpeg[at] === 0xff && jpeg[at + 1] >= 0xc0 && jpeg[at + 1] <= 0xc2) {
      return { height: jpeg.readUInt16BE(at + 5), width: jpeg.readUInt16BE(at + 7) };
    }
  }

  return null;
}

test('a photographed rota leaves as the picture alone, no longer than 1600 px', async ({ page }) => {
  const user = await registerUser();

  await createShiftTemplate(user.token);

  let sent: Buffer | null = null;

  await page.route('**/shifter/v1/import/schedule', async (route) => {
    sent = route.request().postDataBuffer();
    await route.fulfill({ json: { days: [] } });
  });

  await signIn(page, user);
  await openDashboard(page);

  // A real 3000 × 2000 JPEG from this very browser, then the camera's notes put in front of the picture.
  const drawn = await page.evaluate(async () => {
    const canvas = document.createElement('canvas');

    canvas.width = 3000;
    canvas.height = 2000;

    const context = canvas.getContext('2d') as CanvasRenderingContext2D;

    context.fillStyle = '#336699';
    context.fillRect(0, 0, 3000, 2000);

    const blob = await new Promise<Blob>((resolve) => canvas.toBlob((made) => resolve(made as Blob), 'image/jpeg', 0.9));

    return Array.from(new Uint8Array(await blob.arrayBuffer()));
  });
  const photo = withExif(Buffer.from(drawn));

  expect(photo.includes(Buffer.from('Exif\0\0', 'latin1'))).toBe(true);

  await page.getByRole('button', { name: 'Import from a photo', exact: true }).click();

  const dialog = page.locator('dialog[open]');

  await dialog.getByPlaceholder('e.g. Ivanov, or АБ').fill('Probe');
  await dialog.locator('input[type="file"]').setInputFiles({ name: 'rota.jpg', mimeType: 'image/jpeg', buffer: photo });
  await dialog.getByRole('button', { name: 'Read the photo' }).click();

  await expect.poll(() => sent !== null, { timeout: 15_000 }).toBe(true);

  const body = sent as unknown as Buffer;
  const start = body.indexOf(Buffer.from([0xff, 0xd8, 0xff]));

  expect(start).toBeGreaterThan(0);
  expect(body.includes(Buffer.from('filename="photo.jpg"', 'latin1'))).toBe(true);
  expect(body.includes(Buffer.from('Exif\0\0', 'latin1'))).toBe(false);
  expect(body.includes(Buffer.from('50.4501N', 'latin1'))).toBe(false);
  expect(frameSize(body.subarray(start))).toEqual({ width: 1600, height: 1067 });
});

test('a photo from an account that has not agreed is asked about in place, then read', async ({ page }) => {
  const user = await registerUser();

  await createShiftTemplate(user.token);

  let tries = 0;
  let agreed: unknown = null;

  // The server as it answers with a reader set up: refused with a code until
  // the account agrees, read after.
  await page.route('**/shifter/v1/import/schedule', async (route) => {
    tries += 1;

    if (agreed === null) {
      await route.fulfill({
        status: 409,
        json: { status: 409, error: 'Conflict', code: 'consent.photo', message: 'not agreed' },
      });

      return;
    }

    await route.fulfill({ json: { days: [] } });
  });
  await page.route('**/shifter/v1/account/consents', async (route) => {
    agreed = route.request().postDataJSON();
    await route.fulfill({
      json: { model_wording: false, photo_reading: true, model_available: false, photo_available: true },
    });
  });

  await signIn(page, user);
  await openDashboard(page);
  await page.getByRole('button', { name: 'Import from a photo', exact: true }).click();

  const dialog = page.locator('dialog[open]');

  await dialog.getByPlaceholder('e.g. Ivanov, or АБ').fill('Probe');
  await dialog.locator('input[type="file"]').setInputFiles({
    name: 'rota.png',
    mimeType: 'image/png',
    buffer: Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==', 'base64'),
  });
  await dialog.getByRole('button', { name: 'Read the photo' }).click();

  // Asked, not refused: the question is where the button was.
  const ask = dialog.getByRole('group', { name: 'Reading photos' });

  await expect(ask).toBeVisible({ timeout: 15_000 });
  await expect(ask).toContainText('outside service');
  expect(agreed).toBeNull();

  await ask.getByRole('button', { name: 'Agree and read' }).click();

  await expect(dialog.getByText('Nothing found for that name — check the spelling above.')).toBeVisible({ timeout: 15_000 });
  expect(agreed).toEqual({ photo_reading: true });
  expect(tries).toBe(2);
});
