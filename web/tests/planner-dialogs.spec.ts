/* The team planner's two editors are dialogs: named, closed by Escape, with Tab kept inside — the app's Modal, not a div over the page. */
import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { describe, expect, it } from 'vitest';

const PLANNER = readFileSync(join(import.meta.dirname, '../src/components/team/planner.tsx'), 'utf8');

describe('the team planner', () => {
  it('opens both of its editors through Modal', () => {
    expect(PLANNER).toContain("from '@/components/ui/modal'");
    expect(PLANNER.match(/<Modal\b/g)).toHaveLength(2);
  });

  it('draws no overlay of its own over the page', () => {
    // A div with a backdrop and a click handler is not announced as a dialog,
    // lets Tab out to the page behind it and, for the assignment editor, did
    // not even close on Escape.
    expect(PLANNER).not.toMatch(/fixed inset-0/);
  });
});
