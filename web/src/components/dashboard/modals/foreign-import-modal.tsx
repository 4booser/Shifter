'use client';

import { useRef, useState } from 'react';

import { readSession } from '@/lib/api/http';
import { useI18n } from '@/lib/i18n';
import { loadCatalogues, reload } from '@/lib/store/calendar';
import { Alert } from '@/components/ui/bits';
import { Modal } from '@/components/ui/modal';

/**
 * A year of records carried in from whatever somebody used before, and the one
 * way a table gets onto the calendar at all: the server reads the file, shows
 * what it made of it, and writes only days that are not there yet.
 *
 * The sidebar's «Import a spreadsheet» opens it too. That used to be a reader
 * of its own in the page, which built each day out of what the calendar had on
 * screen and saved it whole, and a day in another month went back with nothing
 * on it but the file's column.
 */

interface Preview {
  header: string[];
  mapping: Record<string, number>;
  total: number;
  problems: string[];
  rows: { date: string; hours: string; earned: string; tips: string; place: string; note: string; taken?: boolean }[];
  /** The dates of the file that already have a day here, which the import leaves alone. */
  taken?: string[];
}

/** As many of those dates as are spelled out; the rest are a count. */
const TAKEN_SHOWN = 12;

const asDay = (key: string) => `${key.slice(8)}.${key.slice(5, 7)}.${key.slice(0, 4)}`;

const FIELDS: { id: string; label: string }[] = [
  { id: 'date', label: 'Date' },
  { id: 'hours', label: 'Hours' },
  { id: 'earned', label: 'Earned' },
  { id: 'tips', label: 'Tips' },
  { id: 'place', label: 'Place' },
  { id: 'note', label: 'Note' },
];

export function ForeignImportModal({
  open,
  onClose,
  sheet = false,
}: {
  open: boolean;
  onClose: () => void;
  /** Opened as «Import a spreadsheet»: the same import, introduced to somebody holding a table of their own. */
  sheet?: boolean;
}) {
  const { t, n } = useI18n();

  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<Preview | null>(null);
  const [mapping, setMapping] = useState<Record<string, number>>({});
  const [start, setStart] = useState('12:00');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [done, setDone] = useState<{ days: number; skipped: number; places: number } | null>(null);
  /** Counts the readings asked for, so an answer to an earlier question is not taken for the one asked last. */
  const asked = useRef(0);

  const send = async (path: string, body: FormData) => {
    const response = await fetch(`/shifter/v1/import/${path}`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${readSession()?.access_token ?? ''}` },
      body,
    });

    if (!response.ok) {
      // The server's own reason, in the reader's language where the dictionary
      // has it: a file over the size limit, or the hour's ceiling reached, is
      // not «could not read the file».
      const refusal = (await response.json().catch(() => null)) as { message?: unknown } | null;

      throw new Error(typeof refusal?.message === 'string' ? t(refusal.message) : t('Could not read the file.'));
    }

    return response.json();
  };

  const pick = async (event: React.ChangeEvent<HTMLInputElement>) => {
    const chosen = event.target.files?.[0];

    if (chosen === undefined) return;

    setError(null);
    setDone(null);

    // A workbook is a zip, and read as text it is a page of noise with a
    // header row. Said here, with the way round it, before anything is sent.
    if (/\.xlsx?$/i.test(chosen.name)) {
      // A reading of the file before it, still on its way, has nothing to say here.
      asked.current += 1;
      setFile(null);
      setPreview(null);
      setError(t('This is an Excel file. Save it as CSV first (File → Save as → CSV UTF-8) and choose that.'));

      return;
    }

    setFile(chosen);
    // The columns on screen are the last file's, and are not left there to be chosen from.
    setPreview(null);
    setBusy(true);

    const mine = (asked.current += 1);

    try {
      const body = new FormData();

      body.append('file', chosen);

      const read = (await send('csv/preview', body)) as Preview;

      if (asked.current !== mine) return;

      setPreview(read);
      setMapping(read.mapping);
    } catch (caught) {
      if (asked.current !== mine) return;

      setPreview(null);
      setError(caught instanceof Error ? caught.message : t('Could not read the file.'));
    } finally {
      setBusy(false);
    }
  };

  /**
   * The date column is the one choice that changes what the file is about:
   * pointed elsewhere it names other days, and which of those are taken only
   * the server can say. So it is asked again, by that column.
   */
  const repoint = async (column: number) => {
    const mine = (asked.current += 1);

    setMapping((current) => ({ ...current, date: column }));

    if (file === null || column < 0) return;

    try {
      const body = new FormData();

      body.append('file', file);
      body.append('date', `${column}`);

      const read = (await send('csv/preview', body)) as Preview;

      // The reading only. The other columns are the person's own by now.
      if (asked.current === mine) setPreview(read);
    } catch {
      // The older reading stays, and of this column nothing is claimed.
    }
  };

  const apply = async () => {
    if (file === null) return;

    setBusy(true);
    setError(null);

    try {
      const body = new FormData();

      body.append('file', file);
      body.append('mapping', JSON.stringify(mapping));
      body.append('start', start);

      setDone((await send('csv', body)) as { days: number; skipped: number; places: number });

      // The import can create places, so the catalogues are reloaded too — a calendar full of days pointing at…
      await loadCatalogues();
      reload();
    } catch (caught) {
      setError(caught instanceof Error ? caught.message : t('Could not import the file.'));
    } finally {
      setBusy(false);
    }
  };

  /** How many rows the server said it would skip for one reason. */
  const skipping = (reason: string): number =>
    Number(preview?.problems.find((problem) => problem.startsWith(`${reason}:`))?.split(':')[1] ?? 0);

  const undated = skipping('undated');
  // Counted against the date column the reading was made by. Until the one
  // chosen now has been read, nothing is said about the days it names.
  const asRead = preview !== null && (mapping.date ?? -1) === preview.mapping.date;
  const taken = asRead ? (preview.taken ?? []) : [];

  return (
    <Modal open={open} onClose={onClose} title={t(sheet ? 'Import a spreadsheet' : 'Bring in another app’s records')}>
      <p className="field-hint mb-3">
        {sheet
          ? t('A CSV with one row per day. It adds the days you do not have yet and leaves the ones you have exactly as they are. An Excel sheet goes in once saved as CSV: File → Save as → CSV UTF-8.')
          : t('A CSV from anywhere. Nothing is written until you have looked at the columns below.')}
      </p>

      <input
        type="file"
        accept=".csv,text/csv"
        className="field-input mb-3"
        aria-label={t('Choose a file')}
        onChange={pick}
      />

      {error !== null && <Alert kind="error">{error}</Alert>}

      {done !== null && (
        <Alert kind="good">
          {t('Written')}: {n(done.days, 'days')}
          {done.places > 0 && <>, {t('new places')}: {done.places}</>}
          {done.skipped > 0 && <>, {t('skipped')}: {done.skipped}</>}
        </Alert>
      )}

      {preview !== null && done === null && (
        <>
          <div className="mb-3 flex flex-col gap-2">
            {FIELDS.map((field) => (
              <label key={field.id} className="flex items-center gap-2">
                <span className="w-28 flex-none text-[0.82rem] text-muted">{t(field.label)}</span>
                <select
                  className="field-input flex-1"
                  value={mapping[field.id] ?? -1}
                  onChange={(event) => {
                    const column = Number(event.target.value);

                    if (field.id === 'date') void repoint(column);
                    else setMapping((current) => ({ ...current, [field.id]: column }));
                  }}
                >
                  <option value={-1}>— {t('not in the file')} —</option>
                  {preview.header.map((name, index) => (
                    <option key={`${name}-${index}`} value={index}>
                      {name || `#${index + 1}`}
                    </option>
                  ))}
                </select>
              </label>
            ))}
          </div>

          {/* The file has hours but no clock. */}
          <label className="mb-3 flex items-center gap-2">
            <span className="w-28 flex-none text-[0.82rem] text-muted">{t('Day starts at')}</span>
            <input
              type="time"
              className="field-input flex-1"
              value={start}
              onChange={(event) => setStart(event.target.value)}
            />
          </label>
          <p className="field-hint mb-3">
            {t('The file has no times in it, so this hour is yours, not the file’s. Only the length of the day comes from the import.')}
          </p>

          <div className="mb-3 overflow-x-auto">
            <table className="w-full text-[0.78rem]">
              <thead>
                <tr className="text-faint">
                  {FIELDS.map((field) => (
                    <th key={field.id} className="px-1 pb-1 text-left font-semibold">
                      {t(field.label)}
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {preview.rows.map((row, index) => (
                  <tr key={index} className="border-t border-(--border)">
                    <td
                      className={`px-1 py-1 tabular ${asRead && row.taken === true ? 'font-semibold text-warn-read' : ''}`}
                      title={asRead && row.taken === true ? t('Already on your calendar, so these stay as they are') : undefined}
                    >
                      {row.date}
                    </td>
                    <td className="px-1 py-1 tabular">{row.hours}</td>
                    <td className="px-1 py-1 tabular">{row.earned}</td>
                    <td className="px-1 py-1 tabular">{row.tips}</td>
                    <td className="px-1 py-1">{row.place}</td>
                    <td className="px-1 py-1">{row.note}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <p className="field-hint mb-3">
            {t('Rows in the file')}: {preview.total}
            {undated > 0 && (
              <>
                {' · '}
                <span className="text-warn-read">
                  {t('without a readable date')}: {undated}
                </span>
              </>
            )}
            {asRead && skipping('taken') > 0 && (
              <>
                {' · '}
                <span className="text-warn-read">
                  {t('on days you already have')}: {skipping('taken')}
                </span>
              </>
            )}
            {asRead && skipping('repeated') > 0 && (
              <>
                {' · '}
                <span className="text-warn-read">
                  {t('repeating a date')}: {skipping('repeated')}
                </span>
              </>
            )}
            {' · '}
            {t('Days you already have are left as they are.')}
          </p>

          {/* Which days, by the server's own account, and before the button rather than after it. */}
          {taken.length > 0 && (
            <p className="mb-3 text-[0.85rem] text-warn-read">
              {t('Already on your calendar, so these stay as they are')}: {taken.slice(0, TAKEN_SHOWN).map(asDay).join(', ')}
              {taken.length > TAKEN_SHOWN && `, +${taken.length - TAKEN_SHOWN}`}
            </p>
          )}

          <button
            type="button"
            className="btn btn-primary w-full"
            disabled={busy || (mapping.date ?? -1) < 0}
            onClick={apply}
          >
            {t('Import')}
          </button>
        </>
      )}
    </Modal>
  );
}
