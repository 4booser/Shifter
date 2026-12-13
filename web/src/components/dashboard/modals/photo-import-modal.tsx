'use client';

import { useMemo, useRef, useState } from 'react';

import { calendarApi } from '@/lib/api/calendar';
import { apiErrorMessage, HttpError } from '@/lib/api/http';
import type * as Wire from '@/lib/api/schema';
import { CalendarDayData } from '@/lib/calendar/models';
import { hoursOn } from '@/lib/calendar/shift-hours';
import { PhotoConsentNeeded, PhotoUnreadable, postPhoto } from '@/lib/import/photo';
import { useCalendar, placeShifts } from '@/lib/store/calendar';
import { useI18n } from '@/lib/i18n';
import { useSettings } from '@/lib/settings/store';
import { fireConfetti } from '@/lib/fx';
import { pushToast } from '@/lib/toast';
import { Icon } from '@/components/ui/icon';
import { Modal } from '@/components/ui/modal';
import { PhotoConsent } from '@/components/dashboard/photo-consent';

/** ParsedShiftDto. Start and end are "HH:mm", or null where the sheet gave a code without hours: the person says which shift it is. */
interface ParsedRow extends Omit<Wire.ParsedShiftDto, 'outside'> {
  /** Not in the month asked about, but in a week at its edge. An older server does not say. */
  outside?: boolean;
}

interface ScheduleRead extends Omit<Wire.ScheduleReadDto, 'days'> {
  days: ParsedRow[];
}

interface Draft extends ParsedRow {
  /** Chosen template, matched by times first; null means "skip this one". */
  templateId: number | null;
  /** The day has a shift on it already, by the server's account, and is left alone. */
  conflict: boolean;
  /** No shift, but tips, sales or a note: the new shift goes on beside them. */
  kept: boolean;
}

/**
 * What stands on the days the photo named, by the server's account, or null
 * where it could not be asked. The page holds only the grid on screen, and a
 * rota read off a wall is seldom all inside it: asked of the page, a day in
 * the week after next is free whatever is on it.
 */
async function standingOn(rows: ParsedRow[]): Promise<Map<string, CalendarDayData> | null> {
  const dates = rows.map((row) => row.date).sort();

  if (dates.length === 0) return new Map();

  try {
    const { days } = await calendarApi.days(dates[0], dates[dates.length - 1], { fresh: true });

    return new Map(days.map((day) => [day.date, day]));
  } catch {
    return null;
  }
}

function marked(row: Draft, standing: Map<string, CalendarDayData>): Draft {
  const day = standing.get(row.date);
  const taken = (day?.shifts.length ?? 0) > 0;

  return {
    ...row,
    conflict: taken,
    kept:
      day !== undefined &&
      !taken &&
      ((day.tips ?? 0) !== 0 || (day.tips_cash ?? 0) !== 0 || day.sales.length > 0 || (day.note ?? '') !== ''),
  };
}

/** The rota photographed on the wall becomes a month on the calendar: photo in, model reads it, a person checks… */
export function PhotoImportModal({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t, n } = useI18n();
  const settings = useSettings((state) => state.settings);
  const update = useSettings((state) => state.update);
  const templates = useCalendar((state) => state.templates);
  const month = useCalendar((state) => state.month);

  const [file, setFile] = useState<File | null>(null);
  const [preview, setPreview] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [drafts, setDrafts] = useState<Draft[] | null>(null);
  /** Whether the server has said what stands on the days read off the photo. Nothing is offered for placing until it has. */
  const [checked, setChecked] = useState(false);
  /** The server would not send the photo out before the account agreed to it; asked here, in place of the button. */
  const [asking, setAsking] = useState(false);
  const input = useRef<HTMLInputElement>(null);

  const active = useMemo(() => templates.filter((item) => !item.archived), [templates]);

  const pick = (chosen: File) => {
    setFile(chosen);
    setDrafts(null);
    setChecked(false);
    setAsking(false);
    setError(null);
    setPreview(URL.createObjectURL(chosen));
  };

  /**
   * Times first, then the name: two bars can share a name, not a shift. A
   * date outside the month asked about is left unchosen whatever it matches,
   * so it is placed only by somebody who looked at it.
   */
  const matchTemplate = (row: ParsedRow): number | null => {
    if (row.outside === true) return null;

    return (
      (row.start === null
        ? undefined
        : active.find((item) => {
            const hours = hoursOn(item, row.date);

            return hours.start_time === row.start && hours.end_time === row.end;
          })?.id) ??
      active.find((item) => item.name.toLowerCase() === row.name.toLowerCase())?.id ??
      null
    );
  };

  const recognise = async () => {
    if (file === null || settings.scheduleName.trim() === '') return;

    setBusy(true);
    setError(null);

    try {
      const data = await postPhoto<ScheduleRead>('/shifter/v1/import/schedule', file, {
        employee: settings.scheduleName.trim(),
        year: `${month.year}`,
        month: `${month.month}`,
      });

      const standing = await standingOn(data.days);

      // The rows are kept either way: reading the photo is the part that
      // costs, and a check that failed can be asked again.
      setChecked(standing !== null);
      setDrafts(
        data.days.map((row) =>
          marked({ ...row, templateId: matchTemplate(row), conflict: false, kept: false }, standing ?? new Map()),
        ),
      );
    } catch (caught) {
      if (caught instanceof PhotoConsentNeeded) setAsking(true);
      else if (caught instanceof PhotoUnreadable) setError(t('This file does not open as a picture. Try a JPEG or a PNG.'));
      else if (caught instanceof HttpError && caught.status === 404) setError(t('Photo import is not switched on for this server.'));
      // The server's own reason, in the reader's language: the day's limit,
      // the size, a reader that is down.
      else if (caught instanceof HttpError || caught instanceof TypeError) setError(apiErrorMessage(caught));
      else setError(t('Could not read the photo.'));
    } finally {
      setBusy(false);
    }
  };

  const recheck = async () => {
    if (drafts === null) return;

    setBusy(true);

    const standing = await standingOn(drafts);

    setBusy(false);

    if (standing === null) return;

    setChecked(true);
    // Over the rows as they are now: a shift picked while waiting stays picked.
    setDrafts((current) => (current ?? []).map((row) => marked(row, standing)));
  };

  const chosen = (drafts ?? []).filter((row) => row.templateId !== null && !row.conflict);

  const apply = async () => {
    setBusy(true);
    setError(null);

    const placed = await placeShifts(chosen.map((row) => ({ date: row.date, templateId: row.templateId as number })));

    setBusy(false);

    // The rows marked «day is taken» were left out before the run, and are part of what happened to the photo.
    const taken = (drafts ?? []).filter((row) => row.conflict).length;
    const said = `${t('added')}: ${placed.added}, ${t('already there')}: ${placed.already + taken}`;

    // Short of the whole: the rows stay as read, and the same press tries
    // again. What did land is found there and left alone.
    if (placed.failed > 0) {
      const reason = useCalendar.getState().error;

      setError(`${said}, ${t('failed')}: ${placed.failed}${reason === null ? '' : ` — ${reason}`}`);

      return;
    }

    if (placed.added > 0) fireConfetti({ y: 0.4 });

    pushToast({ icon: '📸', title: t('Schedule imported'), text: said });
    onClose();
    setDrafts(null);
    setChecked(false);
    setFile(null);
    setPreview(null);
  };

  return (
    <Modal open={open} title={t('Import from a photo')} onClose={onClose}>
      <div className="flex flex-col gap-3">
        <label>
          {/* Where the photograph goes. */}
          <p className="field-hint">
            {t('The photo leaves your device: an outside service reads it and sends back the rows. Shifter keeps no copy — only the days you tick below. A rota usually carries other people’s names.')}
          </p>

          <span className="field-label">{t('How you are written in the rota')}</span>
          <input
            className="field-input"
            placeholder={t('e.g. Ivanov, or АБ')}
            value={settings.scheduleName}
            onChange={(event) => update('scheduleName', event.target.value)}
          />
        </label>

        <input
          aria-label={t('Choose a photo')}
          ref={input}
          type="file"
          accept="image/jpeg,image/png,image/webp,image/gif"
          className="hidden"
          onChange={(event) => event.target.files?.[0] && pick(event.target.files[0])}
        />

        <button
          type="button"
          className="grid min-h-32 place-items-center rounded-(--radius) border-2 border-dashed border-border-strong p-3 text-muted hover:border-(--accent)"
          onClick={() => input.current?.click()}
          onDragOver={(event) => event.preventDefault()}
          onDrop={(event) => {
            event.preventDefault();

            const dropped = event.dataTransfer.files[0];

            if (dropped !== undefined) pick(dropped);
          }}
        >
          {preview === null ? (
            <span className="flex flex-col items-center gap-1.5 text-sm">
              <Icon name="download" size={20} className="rotate-180" />
              {t('Drop the rota photo here, or tap to choose')}
            </span>
          ) : (
            // The file just picked, read in the browser: nothing for next/image
            // to fetch or resize.
            // eslint-disable-next-line @next/next/no-img-element
            <img src={preview} alt="" className="max-h-56 rounded-(--radius) object-contain" />
          )}
        </button>

        {error !== null && <p className="text-sm text-danger-read">{error}</p>}

        {drafts === null && asking ? (
          <PhotoConsent
            onAgreed={() => {
              setAsking(false);
              void recognise();
            }}
            onCancel={() => setAsking(false)}
          />
        ) : drafts === null ? (
          <button
            type="button"
            className="btn btn-primary"
            disabled={file === null || busy || settings.scheduleName.trim() === ''}
            onClick={() => void recognise()}
          >
            {busy ? t('Reading…') : t('Read the photo')}
          </button>
        ) : drafts.length === 0 ? (
          <p className="field-hint">{t('Nothing found for that name — check the spelling above.')}</p>
        ) : (
          <>
            <ul className="flex max-h-64 flex-col gap-1 overflow-y-auto">
              {drafts.map((row, index) => (
                <li
                  key={row.date}
                  className={`flex items-center gap-2 rounded-(--radius) border px-2 py-1.5 text-sm ${
                    row.conflict || row.outside === true
                      ? 'border-warn/40 bg-(--warn-soft)'
                      : row.templateId === null
                        ? 'border-danger/40'
                        : 'border-border'
                  }`}
                >
                  <span className="min-w-14 flex-none font-semibold tabular">
                    {row.date.slice(8)}.{row.date.slice(5, 7)}
                    {/* The year where the date is not in the month on screen: a misread is seen before it is placed. */}
                    {(row.outside === true || Number(row.date.slice(0, 4)) !== month.year) && `.${row.date.slice(0, 4)}`}
                  </span>
                  <span className="min-w-0 flex-1 truncate text-muted">
                    {row.name}
                    {row.name === '' ? '' : ' · '}
                    {row.start === null ? t('time ?') : `${row.start}–${row.end}`}
                    {row.outside === true && (
                      <span className="block truncate text-2xs text-warn-read">
                        {t('Not in the month you chose — check the date before placing it.')}
                      </span>
                    )}
                    {row.kept && (
                      <span className="block truncate text-2xs text-warn-read">
                        {t('Has tips, sales or a note — they stay.')}
                      </span>
                    )}
                  </span>
                  {row.conflict ? (
                    <span className="text-2xs font-semibold text-warn-read">{t('day is taken')}</span>
                  ) : (
                    <select
                      aria-label={t('Which shift')}
                      className="field-input !w-32 !px-1.5 !py-0.5 !text-xs"
                      value={row.templateId ?? ''}
                      onChange={(event) =>
                        setDrafts((current) =>
                          (current ?? []).map((item, at) =>
                            at === index
                              ? { ...item, templateId: event.target.value === '' ? null : Number(event.target.value) }
                              : item,
                          ),
                        )
                      }
                    >
                      <option value="">{t('skip')}</option>
                      {active.map((template) => (
                        <option key={template.id} value={template.id}>
                          {template.name}
                        </option>
                      ))}
                    </select>
                  )}
                </li>
              ))}
            </ul>
            {checked ? (
              <button
                type="button"
                className="btn btn-primary"
                disabled={busy || chosen.length === 0}
                onClick={() => void apply()}
              >
                {t('Apply')} · {n(chosen.length, 'days')}
              </button>
            ) : (
              <>
                <p className="text-sm text-danger-read">
                  {t('Could not check which of these days already have shifts. Nothing is placed until that is known.')}
                </p>
                <button type="button" className="btn btn-primary" disabled={busy} onClick={() => void recheck()}>
                  {t('Check again')}
                </button>
              </>
            )}
          </>
        )}
      </div>
    </Modal>
  );
}
