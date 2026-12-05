import { readFileSync } from 'node:fs';
import path from 'node:path';

import { describe, expect, it } from 'vitest';

import { IMPORT_COLUMNS } from '@/lib/export/import-columns';
import RU from '@/lib/i18n/dictionaries.ru';
import UK from '@/lib/i18n/dictionaries.uk';

const shared = JSON.parse(
  readFileSync(path.resolve(import.meta.dirname, '../../shared/import/import.cases.json'), 'utf8'),
) as { columns: string[] };

describe('the spreadsheet import window', () => {
  it('offers exactly the columns the server reads, in its order', () => {
    expect(IMPORT_COLUMNS.map((column) => column.id)).toEqual(shared.columns);
  });

  it('names each of them in both languages', () => {
    for (const column of IMPORT_COLUMNS) {
      expect(RU[column.label], column.label).toBeTruthy();
      expect(UK[column.label], column.label).toBeTruthy();
    }
  });
});
