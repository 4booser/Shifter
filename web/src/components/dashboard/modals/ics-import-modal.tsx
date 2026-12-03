'use client';

import { useMemo, useRef, useState } from 'react';

import { IcsOccurrence, readIcs } from '@/lib/import/ics';
import { EventPlacement, Placed, placeOnCalendar, useCalendar } from '@/lib/store/calendar';
import { useI18n } from '@/lib/i18n';
import { Alert } from '@/components/ui/bits';
import { Modal } from '@/components/ui/modal';

/** Google Calendar → the rota, with a preview and choices. */
type Fate = { kind: 'skip' } | { kind: 'shift'; templateId: number } | { kind: 'event' };

export function IcsImportModal({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { t, n } = useI18n();
  const templates = useCalendar((state) => state.templates);

  const [parsed, setParsed] = useState<ReturnType<typeof readIcs> | null>(null);
  const [fates, setFates] = useState<Record<string, Fate>>({});
  const [busy, setBusy] = useState(false);
  /** How the last run ended, and where it fell short, why: the server's words for it. */
  const [done, setDone] = useState<{ shifts: Placed; events: Placed; reason: string | null } | null>(null);

  const groups = useMemo(() => {
    const map = new Map<string, IcsOccurrence[]>();

    for (const item of parsed?.occurrences ?? []) {
      map.set(item.summary, [...(map.get(item.summary) ?? []), item]);
    }

    return [...map.entries()];
  }, [parsed]);

  const input = useRef<HTMLInputElement>(null);

  const pick = (file: File) => {
    // The run in hand puts its file away when it ends, and would take this one with it.
    if (busy) return;

    setDone(null);

    void file.text().then((text) => {
      const read = readIcs(text);

      setParsed(read);

      // A summary that matches a template's name by heart is probably that
      // shift; everything else starts as an event, and skipping is a click.
      const guesses: Record<string, Fate> = {};

      for (const [summary] of new Map(read.occurrences.map((o) => [o.summary, true]))) {
        const match = templates.find(
          (template) => template.name.toLocaleLowerCase() === summary.toLocaleLowerCase(),
        );

        guesses[summary] = match !== undefined
          ? { kind: 'shift', templateId: match.id }
          : { kind: 'event' };
      }

      setFates(guesses);
    });
  };

  const fateOf = (summary: string): Fate => fates[summary] ?? { kind: 'skip' };
  const nothingChosen = groups.every(([summary]) => fateOf(summary).kind === 'skip');

  const apply = async () => {
    if (parsed === null || busy) return;

    const entries: { date: string; templateId: number }[] = [];
    const items: EventPlacement[] = [];

    for (const [summary, occurrences] of groups) {
      const fate = fateOf(summary);

      for (const item of occurrences) {
        if (fate.kind === 'shift') entries.push({ date: item.date, templateId: fate.templateId });
        else if (fate.kind === 'event') items.push({ name: summary, date: item.date, start: item.start, end: item.end });
      }
    }

    setBusy(true);

    const placed = await placeOnCalendar(entries, items);

    setBusy(false);
    setDone({ ...placed, reason: useCalendar.getState().error });

    // Where something fell short the file stays, and the same press finishes
    // the job: what did land is found there and left alone.
    if (placed.shifts.failed + placed.events.failed > 0) return;

    // Put away, so the button cannot be pressed for it again. The input is
    // emptied too, or choosing the same file once more would not be a change.
    setParsed(null);
    setFates({});

    if (input.current !== null) input.current.value = '';
  };

  const close = () => {
    setParsed(null);
    setFates({});
    setDone(null);

    if (input.current !== null) input.current.value = '';

    onClose();
  };

  /** «Смены — добавлено: 2, уже были: 5»: every entry of the file is in one of the counts. */
  const tally = (label: string, placed: Placed) =>
    `${label} — ${t('added')}: ${placed.added}, ${t('already there')}: ${placed.already}${
      placed.failed > 0 ? `, ${t('failed')}: ${placed.failed}` : ''
    }`;

  const short = done !== null && done.shifts.failed + done.events.failed > 0;

  return (
    <Modal open={open} title={t('Import from a calendar (.ics)')} onClose={close}>
      <div className="flex flex-col gap-3">
        <p className="field-hint">
          {t('Export your Google/Apple calendar as .ics and drop it here. Nothing applies until you say so.')}
        </p>

        {/* The line above says «бросьте сюда» and there was nothing here to drop onto — so a browser did what a browser… */}
        <input
          ref={input}
          aria-label={t('Choose a file')}
          type="file"
          accept=".ics,text/calendar"
          className="hidden"
          onChange={(event) => {
            const file = event.target.files?.[0];

            if (file !== undefined) pick(file);
          }}
        />

        <button
          type="button"
          className="grid min-h-24 place-items-center rounded-(--radius) border-2 border-dashed border-border-strong p-3 text-[0.9rem] text-muted hover:border-(--accent)"
          onClick={() => input.current?.click()}
          onDragOver={(event) => event.preventDefault()}
          onDrop={(event) => {
            event.preventDefault();

            const dropped = event.dataTransfer.files[0];

            if (dropped !== undefined) pick(dropped);
          }}
        >
          {t('Drop the .ics here, or tap to choose')}
        </button>

        {done !== null && (
          <Alert kind={short ? 'error' : 'good'}>
            {tally(t('Shifts'), done.shifts)} · {tally(t('Events'), done.events)}
            {short && done.reason !== null && <> — {done.reason}</>}
          </Alert>
        )}

        {parsed !== null && parsed.unparsed.length > 0 && (
          <Alert kind="info">
            {t('Could not read the repetition of:')} {parsed.unparsed.join(', ')}.{' '}
            {t('They are skipped honestly rather than guessed.')}
          </Alert>
        )}

        {groups.length > 0 && (
          <div className="flex flex-col gap-2">
            {groups.map(([summary, items]) => {
              const fate = fateOf(summary);
              const usual = items.find((item) => item.start !== null);

              return (
                <div key={summary} className="rounded-lg border border-border p-2.5">
                  <div className="flex items-baseline justify-between gap-2">
                    <span className="min-w-0 truncate text-[0.9rem] font-semibold" title={summary}>{summary}</span>
                    <span className="flex-none text-[0.78rem] text-muted tabular">
                      {n(items.length, 'days')}
                      {usual?.start !== null && usual !== undefined && ` · ${usual.start}${usual.end !== null ? `–${usual.end}` : ''}`}
                    </span>
                  </div>
                  <select
                    aria-label={t('What to do with these days')}
                    className="field-input mt-1.5 !py-1.5 !text-[0.85rem]"
                    value={fate.kind === 'shift' ? `shift:${fate.templateId}` : fate.kind}
                    onChange={(event) => {
                      const value = event.target.value;

                      setFates({
                        ...fates,
                        [summary]: value.startsWith('shift:')
                          ? { kind: 'shift', templateId: Number(value.slice(6)) }
                          : value === 'event'
                            ? { kind: 'event' }
                            : { kind: 'skip' },
                      });
                    }}
                  >
                    {templates.map((template) => (
                      <option key={template.id} value={`shift:${template.id}`}>
                        {t('Shift')}: {template.name}
                      </option>
                    ))}
                    <option value="event">{t('An event (not work)')}</option>
                    <option value="skip">{t('Skip')}</option>
                  </select>
                </div>
              );
            })}

            <button
              type="button"
              className="btn btn-primary"
              disabled={busy || nothingChosen}
              onClick={() => void apply()}
            >
              {busy ? t('Placing…') : t('Place onto the calendar')}
            </button>
          </div>
        )}
      </div>
    </Modal>
  );
}
