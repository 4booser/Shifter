'use client';

import { useRef, useState } from 'react';

import { readSession } from '@/lib/api/http';
import { IMPORT_COLUMNS } from '@/lib/export/import-columns';
import { useI18n } from '@/lib/i18n';
import { loadCatalogues, reload } from '@/lib/store/calendar';
import { Alert } from '@/components/ui/bits';
import { Modal } from '@/components/ui/modal';

/**
 * A year of records carried in from whatever somebody used before, and the one
 * way a table gets onto the calendar at all: the server reads the file, a CSV
 * or an Excel workbook, shows what it made of it, and writes only days that
 * are not there yet, by the same rules a day saved by hand answers to.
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
  rows: {
    date: string;
    /** The date as it will be written, or null where none could be read. Absent from an older server. */
    day?: string | null;
    hours: string;
    earned: string;
    tips: string;
    place: string;
    currency?: string;
    note: string;
    taken?: boolean;
    /** Why this row will be left out, in the server's words. */
    problem?: string | null;
  }[];
  /** The dates of the file that already have a day here, which the import leaves alone. */
  taken?: string[];
  /** Which way round 03/04 was read. */
  order?: Order;
  /** No date of the file said which way round it is written. */
  ambiguous?: boolean;
}

type Order = 'dmy' | 'mdy';

/** As many of those dates as are spelled out; the rest are a count. */
const TAKEN_SHOWN = 12;

const asDay = (key: string) => `${key.slice(8)}.${key.slice(5, 7)}.${key.slice(0, 4)}`;

const FIELDS = IMPORT_COLUMNS;

/** Counts the server gives for rows it will leave out, each with the words it is shown under. */
const LEFT_OUT: { reason: string; label: string }[] = [
  { reason: 'undated', label: 'without a readable date' },
  { reason: 'hours', label: 'with hours that are not a day’s' },
  { reason: 'invalid', label: 'with amounts a day cannot keep' },
  { reason: 'currency', label: 'with a currency that is not a code' },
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
  /** The order a person chose for the dates, or null while the file's own reading stands. */
  const [order, setOrder] = useState<Order | null>(null);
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
    setOrder(null);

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
   * Any column pointed elsewhere, or the order of the dates chosen, changes
   * what the file says: which days it names, which of those are taken, and
   * which rows the rules leave out. Only the server can say, so it is asked
   * again by the whole mapping, and the reading on screen is always the one
   * the import will write. Where it cannot be asked, the choice is put back
   * and said, rather than left showing one thing and writing another.
   */
  const reread = async (next: Record<string, number>, chosen: Order | null) => {
    const mine = (asked.current += 1);
    const before = { mapping, order };

    setMapping(next);
    setOrder(chosen);

    if (file === null) return;

    try {
      const body = new FormData();

      body.append('file', file);
      body.append('mapping', JSON.stringify(next));
      if (chosen !== null) body.append('order', chosen);

      const read = (await send('csv/preview', body)) as Preview;

      if (asked.current === mine) setPreview(read);
    } catch (caught) {
      if (asked.current !== mine) return;

      setMapping(before.mapping);
      setOrder(before.order);
      setError(caught instanceof Error ? caught.message : t('Could not read the file.'));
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
      // The order the preview was read in, so what is written is what was shown.
      body.append('order', preview?.order ?? 'dmy');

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

  // Said against the columns the reading was made by. Until the ones chosen
  // now have been read, nothing is said about the days or the rows they name.
  const asRead =
    preview !== null && FIELDS.every((field) => (mapping[field.id] ?? -1) === (preview.mapping[field.id] ?? -1));
  const taken = asRead ? (preview.taken ?? []) : [];
  // Words that came out as «����» are a file in an encoding the server could
  // not tell, and the way out is to save it again in one it can.
  const garbled = preview?.header.some((name) => name.includes('\uFFFD')) ?? false;
  // Asked only where a date like 03/04 is in the file and nothing in it says
  // which way round; a choice once made stays offered.
  const askOrder = preview !== null && (preview.ambiguous === true || order !== null);

  return (
    <Modal open={open} onClose={onClose} title={t(sheet ? 'Import a spreadsheet' : 'Bring in another app’s records')}>
      <p className="field-hint mb-3">
        {sheet
          ? t('A CSV or an Excel workbook with one row per day. It adds the days you do not have yet and leaves the ones you have exactly as they are.')
          : t('A CSV or an Excel workbook from anywhere. Nothing is written until you have looked at the columns below.')}
      </p>
      <p className="field-hint mb-3">
        {t('Columns it reads:')} {FIELDS.map((field) => t(field.label)).join(' · ')}
      </p>

      <input
        type="file"
        accept=".csv,.xlsx,text/csv,application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"
        className="field-input mb-3"
        aria-label={t('Choose a file')}
        onChange={pick}
      />

      {error !== null && <Alert kind="error">{error}</Alert>}

      {garbled && done === null && (
        <Alert kind="error">{t('Some words in the file did not read. Save it as CSV UTF-8, or as an Excel workbook, and choose it again.')}</Alert>
      )}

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

                    setError(null);
                    // Another date column is read in its own order, not the one chosen for the last.
                    void reread({ ...mapping, [field.id]: column }, field.id === 'date' ? null : order);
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

          {askOrder && (
            <label className="mb-3 flex items-center gap-2">
              <span className="w-28 flex-none text-[0.82rem] text-muted">{t('Dates are written')}</span>
              <select
                className="field-input flex-1"
                value={preview.order ?? 'dmy'}
                onChange={(event) => {
                  setError(null);
                  void reread(mapping, event.target.value as Order);
                }}
              >
                <option value="dmy">{t('day first: 03/04 is the 3rd of April')}</option>
                <option value="mdy">{t('month first: 03/04 is the 4th of March')}</option>
              </select>
            </label>
          )}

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
                {preview.rows.map((row, index) => {
                  const refused = asRead && typeof row.problem === 'string';

                  return (
                    <tr
                      key={index}
                      className={`border-t border-(--border) ${refused ? 'text-faint line-through' : ''}`}
                      title={refused ? t(row.problem as string) : undefined}
                    >
                      <td
                        className={`px-1 py-1 tabular ${asRead && row.taken === true ? 'font-semibold text-warn-read' : ''}`}
                        title={asRead && row.taken === true ? t('Already on your calendar, so these stay as they are') : row.date}
                      >
                        {/* The date as it will be written, so a month moved by the wrong order shows here. */}
                        {asRead && typeof row.day === 'string' ? asDay(row.day) : row.date}
                      </td>
                      <td className="px-1 py-1 tabular">{row.hours}</td>
                      <td className="px-1 py-1 tabular">{row.earned}</td>
                      <td className="px-1 py-1 tabular">{row.tips}</td>
                      <td className="px-1 py-1">{row.place}</td>
                      <td className="px-1 py-1">{row.currency ?? ''}</td>
                      <td className="px-1 py-1">{row.note}</td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>

          <p className="field-hint mb-3">
            {t('Rows in the file')}: {preview.total}
            {LEFT_OUT.filter(({ reason }) => skipping(reason) > 0).map(({ reason, label }) => (
              <span key={reason}>
                {' · '}
                <span className="text-warn-read">
                  {t(label)}: {skipping(reason)}
                </span>
              </span>
            ))}
            {skipping('note-cut') > 0 && (
              <>
                {' · '}
                <span className="text-warn-read">
                  {t('notes cut to 500 characters')}: {skipping('note-cut')}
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
            disabled={busy || !asRead || (mapping.date ?? -1) < 0}
            onClick={apply}
          >
            {t('Import')}
          </button>
        </>
      )}
    </Modal>
  );
}
