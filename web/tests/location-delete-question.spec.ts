import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import type { WorkLocation } from '@/lib/calendar/models';

const store = vi.hoisted(() => ({
  templates: [{ location_id: 7 }, { location_id: 7 }] as { location_id: number | null }[],
}));

vi.mock('@/lib/store/calendar', () => ({
  useCalendar: (select: (held: typeof store) => unknown) => select(store),
  catalogueActions: { deleteLocation: vi.fn(), archiveLocation: vi.fn() },
}));

vi.mock('@/lib/i18n', () => ({
  useI18n: () => ({ t: (key: string) => key, n: (count: number, key: string) => `n(${count}, ${key})` }),
}));

const { catalogueActions } = await import('@/lib/store/calendar');
const { LocationDeleteDialog, archiveInstead, confirmDeleteLocation, deleteAsAsked, leaveLocationDelete, locationDeleteQuestion } =
  await import('@/components/dashboard/modals/location-delete');

const actions = vi.mocked(catalogueActions);
const place = { id: 7, name: 'Бар' } as WorkLocation;

/** The dialog as the page would draw it now: the server render cannot follow the store, so it is handed what the store holds. */
const drawn = () => renderToStaticMarkup(createElement(LocationDeleteDialog, locationDeleteQuestion.getState()));

/** Says the shifts still hold the place, as the store does on the server's `location.in_use`. */
const refusedOnce = () =>
  actions.deleteLocation.mockImplementationOnce(async (_id, _detach, onConflict) => onConflict?.('Shifts still use this place.'));

const SOURCE = readFileSync(
  join(import.meta.dirname, '../src/components/dashboard/modals/location-delete.tsx'),
  'utf8',
);

beforeEach(() => {
  vi.clearAllMocks();
  leaveLocationDelete();
});

describe('deleting a place', () => {
  it('asks in the page’s own dialog, never the browser’s', () => {
    expect(SOURCE).not.toMatch(/window\.confirm|\bconfirm\(/);
    expect(SOURCE).toContain("from '@/components/ui/modal'");
  });

  it('draws nothing until asked, then the first question with keeping the place first', () => {
    expect(drawn()).toBe('');

    confirmDeleteLocation(place);

    const html = drawn();

    expect(html).toContain('<dialog');
    expect(html).toContain('Delete: Бар');
    expect(html).toContain('Delete this? It cannot be undone.');
    // Cancel comes before the answer that deletes, in the order Tab walks.
    expect(html.indexOf('>Cancel<')).toBeLessThan(html.indexOf('>Delete<'));
    expect(html).not.toContain('Archive');
  });

  it('deletes at once when nothing holds the place, and the question goes', async () => {
    confirmDeleteLocation(place);
    await deleteAsAsked();

    expect(actions.deleteLocation).toHaveBeenCalledWith(7, false, expect.any(Function));
    expect(drawn()).toBe('');
  });

  it('turns a refusal into the second question, counted from the page’s own shifts, and detaches only when told', async () => {
    confirmDeleteLocation(place);
    refusedOnce();
    await deleteAsAsked();

    const html = drawn();

    expect(html).toContain('n(2, shifts)');
    expect(html).toContain('Detach those shifts from the place and delete it anyway?');
    expect(html).toContain('>Archive<');
    expect(html).toContain('>Detach and delete<');

    await deleteAsAsked();

    expect(actions.deleteLocation).toHaveBeenLastCalledWith(7, true, expect.any(Function));
    expect(drawn()).toBe('');
  });

  it('archives instead when asked to, and keeps the question with the reason when that fails', async () => {
    confirmDeleteLocation(place);
    refusedOnce();
    await deleteAsAsked();

    actions.archiveLocation.mockRejectedValueOnce(new Error('offline'));
    await archiveInstead();

    expect(actions.archiveLocation).toHaveBeenCalledWith(7, true);
    expect(drawn()).toContain('text-danger');

    await archiveInstead();

    expect(drawn()).toBe('');
  });

  it('asks nothing more once the person has closed the question while the answer was on its way', async () => {
    confirmDeleteLocation(place);

    let answer: () => void = () => undefined;

    actions.deleteLocation.mockImplementationOnce(
      (_id, _detach, onConflict) =>
        new Promise<void>((resolve) => {
          answer = () => {
            onConflict?.('Shifts still use this place.');
            resolve();
          };
        }),
    );

    const asked = deleteAsAsked();

    leaveLocationDelete();
    answer();
    await asked;

    expect(drawn()).toBe('');
  });

  it('keeps a later question’s buttons held while its own answer is on the way, whatever an earlier answer does', async () => {
    const pending: (() => void)[] = [];

    actions.deleteLocation.mockImplementation(
      () => new Promise<void>((resolve) => void pending.push(resolve)),
    );

    confirmDeleteLocation(place);
    const first = deleteAsAsked();

    leaveLocationDelete();
    confirmDeleteLocation({ id: 8, name: 'Кафе' } as WorkLocation);
    const second = deleteAsAsked();

    pending[0]();
    await first;

    expect(locationDeleteQuestion.getState().busy).toBe(true);
    expect(locationDeleteQuestion.getState().asking?.location.id).toBe(8);

    pending[1]();
    await second;

    expect(locationDeleteQuestion.getState()).toMatchObject({ asking: null, busy: false });
    actions.deleteLocation.mockReset();
  });

  it('reads the question with the button the focus lands on, and says a failure out loud', async () => {
    confirmDeleteLocation(place);

    const id = /<p id="([^"]+)"/.exec(drawn())?.[1];

    expect(id).toBeDefined();
    expect(drawn()).toContain(`aria-describedby="${id}"`);

    refusedOnce();
    await deleteAsAsked();
    actions.archiveLocation.mockRejectedValueOnce(new Error('offline'));
    await archiveInstead();

    expect(drawn()).toContain('role="alert"');
  });
});
