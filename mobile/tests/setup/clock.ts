/*
 * The suite, run on a day that has not come yet.
 *
 * A spec that writes a date down and leaves everything around it on the real
 * clock passes until the calendar moves past that date, and then fails on a
 * morning when nobody touched it: two files here did exactly that on the first
 * of December and took the deploy with them. SHIFTER_TEST_DAYS_AHEAD moves
 * «now» forward for the whole run, before any module has been imported and
 * read the date, so CI finds the next one of those weeks early.
 *
 * Unset, this file does nothing.
 */
const ahead = Number(process.env.SHIFTER_TEST_DAYS_AHEAD ?? 0);

if (Number.isFinite(ahead) && ahead !== 0) {
  const Real = Date;
  const shift = ahead * 86_400_000;

  class Ahead extends Real {
    constructor(...given: unknown[]) {
      if (given.length === 0) super(Real.now() + shift);
      else super(...(given as [number]));
    }

    static override now(): number {
      return Real.now() + shift;
    }
  }

  globalThis.Date = Ahead as DateConstructor;
}
