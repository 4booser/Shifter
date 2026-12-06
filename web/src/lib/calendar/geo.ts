/** Great-circle distance, metres. */
export function distanceMetres(
  latitudeA: number,
  longitudeA: number,
  latitudeB: number,
  longitudeB: number,
): number {
  const radius = 6_371_000;
  const rad = (degrees: number) => (degrees * Math.PI) / 180;

  const dLat = rad(latitudeB - latitudeA);
  const dLon = rad(longitudeB - longitudeA);

  const a =
    Math.sin(dLat / 2) ** 2 +
    Math.cos(rad(latitudeA)) * Math.cos(rad(latitudeB)) * Math.sin(dLon / 2) ** 2;

  return 2 * radius * Math.asin(Math.sqrt(a));
}

/**
 * Why the browser gave no position, as the English phrase that is also the
 * dictionary key. A refusal is the person's or the browser's to undo, a
 * timeout is worth another try, and anything else is the device itself; each
 * says what to do next, where the button used to just stop spinning.
 */
export function noPositionReason(error: { code: number } | null): string {
  switch (error?.code) {
    case 1:
      return 'The browser did not share your location. Allow location access for this site and try again.';
    case 3:
      return 'Finding your location took too long. Try again, ideally by a window or outside.';
    case 2:
      return 'The device could not tell where it is. Try again in a moment.';
    default:
      return 'This browser cannot tell where you are.';
  }
}
