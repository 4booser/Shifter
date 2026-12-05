/* One send at a time from a form: the lock every dialog that creates something goes through. */
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

import { createSubmitLock } from '@/lib/submit-lock';

/** A send that waits until the test lets it answer. */
function pending<T>() {
  let settle!: (value: T) => void;
  let fail!: (error: unknown) => void;
  const promise = new Promise<T>((resolve, reject) => {
    settle = resolve;
    fail = reject;
  });

  return { promise, settle, fail };
}

describe('the submit lock', () => {
  it('sends once for two presses in the same tick', async () => {
    // A double click lands both clicks before React draws the button
    // disabled, so the lock has to be taken by the first click itself.
    const lock = createSubmitLock();
    const answer = pending<string>();
    let sent = 0;

    const send = () => {
      sent++;

      return answer.promise;
    };

    const first = lock.run(send);
    const second = lock.run(send);

    expect(sent).toBe(1);
    expect(await second).toBeUndefined();

    answer.settle('saved');

    expect(await first).toBe('saved');
    expect(sent).toBe(1);
  });

  it('says it is busy while the send is out, and not after', async () => {
    const seen: boolean[] = [];
    const lock = createSubmitLock((held) => seen.push(held));
    const answer = pending<void>();

    const running = lock.run(() => answer.promise);

    expect(lock.held).toBe(true);

    answer.settle();
    await running;

    expect(lock.held).toBe(false);
    expect(seen).toEqual([true, false]);
  });

  it('opens again after a send that failed, so the person can try again', async () => {
    const lock = createSubmitLock();

    await expect(lock.run(() => Promise.reject(new Error('refused')))).rejects.toThrow('refused');

    expect(lock.held).toBe(false);
    expect(await lock.run(() => Promise.resolve(2))).toBe(2);
  });

  it('stays shut after a send that worked when asked to, and opens after one that failed', async () => {
    const lock = createSubmitLock();

    await lock.run(() => Promise.resolve(), { keepOnSuccess: true });

    expect(lock.held).toBe(true);
    expect(await lock.run(() => Promise.resolve('again'))).toBeUndefined();

    const other = createSubmitLock();

    await expect(other.run(() => Promise.reject(new Error('no')), { keepOnSuccess: true })).rejects.toThrow();
    expect(other.held).toBe(false);
  });

  it('is what every dialog that creates something sends through', () => {
    // The five dialogs that used to send twice, and the two that had their
    // own flag: one pattern, so the next dialog copies the right one.
    const forms = [
      'components/dashboard/modals/payout-modal.tsx',
      'components/dashboard/modals/location-modal.tsx',
      'components/dashboard/modals/shift-modal.tsx',
      'components/dashboard/modals/sales-modal.tsx',
      'components/dashboard/modals/event-template-modal.tsx',
      'components/dashboard/modals/event-modal.tsx',
      'components/dashboard/first-run.tsx',
    ];

    for (const form of forms) {
      const source = readFileSync(join(import.meta.dirname, '../src', form), 'utf8');

      expect(source, form).toContain('useSubmitLock()');
      expect(source, form).not.toMatch(/const \[(saving|busy), set(Saving|Busy)\]/);
    }
  });
});
