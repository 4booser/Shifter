'use client';

import { api, HttpError } from '@/lib/api/http';

/**
 * A photographed rota or receipt on its way to be read.
 *
 * The file a person picks carries what the camera wrote around the picture:
 * where it was taken, on which phone, at what minute. A photo moved from a
 * phone to a computer keeps all of it, and reading a rota needs none of it.
 * Drawn onto a canvas and encoded again, the picture is all that is left, and
 * a frame no longer than LONG_SIDE is also smaller to send and to read.
 */

/** Past this the reader scales the picture down anyway; text on a rota stays legible well below it. */
export const LONG_SIDE = 1600;

const QUALITY = 0.85;

/** The size a picture is drawn at: whole pixels, the long side at most `limit`, never enlarged. */
export function fitWithin(width: number, height: number, limit = LONG_SIDE): { width: number; height: number } {
  const scale = Math.min(1, limit / Math.max(width, height));

  return {
    width: Math.max(1, Math.round(width * scale)),
    height: Math.max(1, Math.round(height * scale)),
  };
}

/**
 * The picture alone, as a JPEG. Turned upright first, since the turn is one of
 * the things the camera wrote down and goes with the rest. Throws when the
 * browser cannot open the file as a picture: sent as it is, it would carry
 * everything this is here to drop.
 */
export async function cleanPhoto(file: Blob): Promise<Blob> {
  // An older browser that does not know the option refuses the whole call;
  // asked plainly it still draws the picture, upright on every engine that
  // turns pictures by their EXIF at all.
  const bitmap = await createImageBitmap(file, { imageOrientation: 'from-image' }).catch(() => createImageBitmap(file));

  try {
    const size = fitWithin(bitmap.width, bitmap.height);
    const canvas = document.createElement('canvas');

    canvas.width = size.width;
    canvas.height = size.height;

    const context = canvas.getContext('2d');

    if (context === null) throw new Error('No canvas to draw the photo on.');

    // JPEG has no transparency; a PNG screenshot's clear corners come out
    // white rather than black.
    context.fillStyle = '#ffffff';
    context.fillRect(0, 0, size.width, size.height);
    context.drawImage(bitmap, 0, 0, size.width, size.height);

    return await new Promise<Blob>((resolve, reject) =>
      canvas.toBlob(
        (blob) => (blob === null ? reject(new Error('The photo could not be encoded.')) : resolve(blob)),
        'image/jpeg',
        QUALITY,
      ),
    );
  } finally {
    bitmap.close();
  }
}

/** The server's answer to a photo from an account that has not agreed to it being read outside. */
export class PhotoConsentNeeded extends Error {
  constructor() {
    super('consent.photo');
  }
}

/** The photo could not be opened as a picture here, so it was not sent. */
export class PhotoUnreadable extends Error {}

/**
 * Sends a photo to be read, cleaned first, and resolves with what the server
 * read. It goes through the same door as every other request: a token that
 * ran out while the tab sat idle is renewed and the photo sent again, and a
 * refusal throws the server's own HttpError, whose words apiErrorMessage
 * puts in the reader's language. The one refusal a client answers by asking
 * throws PhotoConsentNeeded instead, and the caller asks in the very action
 * that needed it.
 */
export async function postPhoto<T>(path: string, file: Blob, fields: Record<string, string> = {}): Promise<T> {
  let clean: Blob;

  try {
    clean = await cleanPhoto(file);
  } catch {
    throw new PhotoUnreadable();
  }

  const body = new FormData();

  // The name is what the server reads the kind from, and the picture is a JPEG now whatever it was before.
  body.append('photo', clean, 'photo.jpg');

  for (const [name, value] of Object.entries(fields)) body.append(name, value);

  try {
    return await api<T>(path, { method: 'POST', body });
  } catch (error) {
    if (error instanceof HttpError && error.status === 409 && error.code === 'consent.photo') {
      throw new PhotoConsentNeeded();
    }

    throw error;
  }
}
