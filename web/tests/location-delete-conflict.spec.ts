import { beforeEach, describe, expect, it, vi } from 'vitest';

import { HttpError } from '@/lib/api/http';
import { calendarApi } from '@/lib/api/calendar';
import { catalogueActions, useCalendar } from '@/lib/store/calendar';

vi.mock('@/lib/api/calendar', () => ({
  calendarApi: { deleteLocation: vi.fn() },
}));

const api = vi.mocked(calendarApi);

/**
 * Deleting a place asks about detaching its shifts only when the server said
 * shifts still use it. Any other 409 — a write that raced this one — is an
 * error like the rest, not a reason to offer to detach and delete.
 */
describe('a refused delete of a place', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    useCalendar.setState({ error: null, locations: [{ id: 7, name: 'Бар' }] } as never);
  });

  it('asks about detaching when shifts still use the place', async () => {
    api.deleteLocation.mockRejectedValueOnce(new HttpError(409, 'Shifts still use this place.', 'location.in_use'));
    const onConflict = vi.fn();

    await catalogueActions.deleteLocation(7, false, onConflict);

    expect(onConflict).toHaveBeenCalledTimes(1);
    expect(useCalendar.getState().error).toBeNull();
  });

  it('shows any other conflict as an error and asks nothing', async () => {
    api.deleteLocation.mockRejectedValueOnce(
      new HttpError(409, 'Someone else changed this at the same time.', 'conflict.duplicate'),
    );
    const onConflict = vi.fn();

    await catalogueActions.deleteLocation(7, false, onConflict);

    expect(onConflict).not.toHaveBeenCalled();
    expect(useCalendar.getState().error).not.toBeNull();
    expect(useCalendar.getState().locations).toHaveLength(1);
  });
});
