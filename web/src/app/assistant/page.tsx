'use client';

import Link from 'next/link';
import { useCallback, useEffect, useRef, useState } from 'react';

import { AssistantGap, AssistantMessage, AssistantReport, assistantApi } from '@/lib/api/assistant';
import { Consents, consentsApi } from '@/lib/api/consents';
import { apiErrorMessage } from '@/lib/api/http';
import {
  YearMonth,
  addMonths,
  currentMonth,
  monthBounds,
  monthLabel,
  todayKey,
  weekBounds,
} from '@/lib/calendar/calendar-date';
import { useI18n } from '@/lib/i18n';
import { useSettings } from '@/lib/settings/store';
import { Shell } from '@/components/layout/shell';
import { RaiseCasePanel } from '@/components/dashboard/raise-case';
import { Alert } from '@/components/ui/bits';
import { Icon } from '@/components/ui/icon';
import { useTitle } from '@/lib/use-title';

export default function AssistantPage() {
  return (
    <Shell>
      <Assistant />
    </Shell>
  );
}

/** monthBounds works from a day inside the month, so the first of it will do. */
const firstOf = ({ year, month }: YearMonth) => `${year}-${`${month}`.padStart(2, '0')}-01`;

type Span = 'day' | 'week' | 'month' | 'year';

const SPAN_LABEL: Record<Span, string> = {
  day: 'Today',
  week: 'Week',
  month: 'Month',
  year: 'Year',
};

/** The days a written-out period covers. */
function spanBounds(span: Span, month: YearMonth): { from: string; to: string } {
  if (span === 'day') return { from: todayKey(), to: todayKey() };

  if (span === 'week') return weekBounds(todayKey());

  if (span === 'year') {
    const year = currentMonth().year;

    return { from: `${year}-01-01`, to: `${year}-12-31` };
  }

  return monthBounds(firstOf(month));
}

/** The assistant. */
function Assistant() {
  const { t, lang } = useI18n();
  // The answers write sums inside their sentences, the way these say to.
  const settings = useSettings((state) => state.settings);

  useTitle('Assistant');

  // What people actually want to know, offered before they have to phrase
  // it, in their own language: the server reads all three. Written out here
  // rather than in a list so the dictionary check sees each one.
  const openers = [
    t('How much did I earn this month?'),
    t('How much is my hour worth?'),
    t('When will the money come?'),
    t('What was the best day?'),
    t('How much did tips bring?'),
    t('Where did I earn more?'),
  ];

  const [thread, setThread] = useState<AssistantMessage[]>([]);
  const [gaps, setGaps] = useState<AssistantGap[]>([]);
  const [draft, setDraft] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [month, setMonth] = useState<YearMonth>(currentMonth());
  const [span, setSpan] = useState<Span>('month');
  const [report, setReport] = useState<AssistantReport | null>(null);
  const [writing, setWriting] = useState(false);
  const [consents, setConsents] = useState<Consents | null>(null);

  const bottom = useRef<HTMLDivElement>(null);

  useEffect(() => {
    void assistantApi.messages().then(setThread).catch(() => undefined);
    void assistantApi.gaps(todayKey(), lang).then(setGaps).catch(() => undefined);
  }, [lang]);

  useEffect(() => {
    void consentsApi.get().then(setConsents).catch(() => undefined);
  }, []);

  useEffect(() => {
    bottom.current?.scrollIntoView({ behavior: 'smooth', block: 'end' });
  }, [thread.length, busy]);

  const ask = useCallback(
    async (text: string) => {
      const question = text.trim();

      if (question === '' || busy) return;

      setBusy(true);
      setError(null);
      setDraft('');

      // The question shows immediately: waiting for a round trip to see your
      // own words typed back is the thing that makes a chat feel broken.
      const mine: AssistantMessage = {
        id: -Date.now(),
        role: 'user',
        text: question,
        source: null,
        created_at: new Date().toISOString(),
      };

      setThread((current) => [...current, mine]);

      try {
        const bounds = monthBounds(firstOf(currentMonth()));
        const answer = await assistantApi.ask(question, bounds.from, bounds.to, todayKey(), settings);

        setThread((current) => [...current, answer]);
      } catch (caught) {
        setError(apiErrorMessage(caught));
        setThread((current) => current.filter((message) => message.id !== mine.id));
        setDraft(question);
      } finally {
        setBusy(false);
      }
    },
    [busy, settings],
  );

  const makeReport = async () => {
    setWriting(true);
    setError(null);

    try {
      const bounds = spanBounds(span, month);

      setReport(await assistantApi.report(bounds.from, bounds.to, settings));
    } catch (caught) {
      setError(apiErrorMessage(caught));
    } finally {
      setWriting(false);
    }
  };

  return (
    <div className="flex flex-col gap-4 lg:grid lg:grid-cols-[minmax(0,3fr)_minmax(0,2fr)] lg:items-start">
      {/* ==== The thread ==== */}
      {/* The floor is there so the card stops jumping as answers arrive; before the first question there is nothing to… */}
      <section className={`card flex flex-col gap-3 p-4 ${thread.length > 0 ? 'min-h-[26rem]' : ''}`}>
        <header className="flex items-center justify-between gap-2">
          <h1 className="flex items-center gap-2 text-[1.05rem] font-bold">
            <Icon name="spark" size={16} className="text-(--accent-read)" />
            {t('Ask about your own months')}
          </h1>
          {thread.length > 0 && (
            <button
              type="button"
              className="btn btn-quiet btn-sm"
              onClick={() => {
                void assistantApi.clear().then(() => setThread([]));
              }}
            >
              <Icon name="trash" size={12} />
              {t('Clear')}
            </button>
          )}
        </header>

        {thread.length === 0 && (
          <p className="field-hint">
            {t('Everything it answers with was counted from your own shifts — it never invents a figure.')}
          </p>
        )}

        <div className="flex flex-1 flex-col gap-2.5 overflow-y-auto pr-1">
          {thread.map((message) => (
            <article
              key={message.id}
              className={
                message.role === 'user'
                  ? 'ml-auto max-w-[85%] rounded-(--radius) bg-(--accent) px-3 py-2 text-[0.9rem] text-(--accent-ink)'
                  : 'mr-auto max-w-[92%] rounded-(--radius) border border-border bg-surface-2 px-3 py-2 text-[0.9rem]'
              }
            >
              <p className="whitespace-pre-wrap">{message.text}</p>
              {message.role === 'assistant' && (
                <p className="mt-1 text-[0.7rem] text-muted">
                  {message.source === 'model' ? t('worded by the model') : t('counted and worded by Shifter')}
                </p>
              )}
            </article>
          ))}

          {busy && (
            <div className="mr-auto flex gap-1 rounded-(--radius) border border-border bg-surface-2 px-3 py-2.5">
              {[0, 1, 2].map((dot) => (
                <span
                  key={dot}
                  className="h-1.5 w-1.5 animate-pulse rounded-full bg-muted"
                  style={{ animationDelay: `${dot * 150}ms` }}
                />
              ))}
            </div>
          )}

          <div ref={bottom} />
        </div>

        {error !== null && <Alert>{error}</Alert>}

        {thread.length === 0 && lang === 'en' && (
          <p className="field-hint">{t('The assistant answers in Russian or Ukrainian for now.')}</p>
        )}

        {thread.length === 0 && (
          <div className="flex flex-wrap gap-1.5">
            {openers.map((opener) => (
              <button
                key={opener}
                type="button"
                className="btn btn-quiet btn-sm"
                onClick={() => void ask(opener)}
              >
                {opener}
              </button>
            ))}
          </div>
        )}

        <form
          className="flex gap-2"
          onSubmit={(event) => {
            event.preventDefault();
            void ask(draft);
          }}
        >
          <input
            className="field-input flex-1"
            value={draft}
            maxLength={500}
            aria-label={t('Your question')}
            placeholder={t('Ask about a month, a day, an hour…')}
            onChange={(event) => setDraft(event.target.value)}
          />
          <button type="submit" className="btn btn-primary" disabled={busy || draft.trim() === ''}>
            <Icon name="spark" size={14} />
            {t('Ask')}
          </button>
        </form>

        <ModelNote consents={consents} />
      </section>

      <div className="flex flex-col gap-4">
        <GapCards gaps={gaps} onAnswered={(id) => setGaps((current) => current.filter((gap) => gap.id !== id))} />

        {/* ==== The written-out period ==== */}

      {/* ==== The conversation about money, prepared in advance ==== */}
      <RaiseCasePanel />
        <section className="card flex flex-col gap-3 p-4">
          <h2 className="flex items-center gap-2 text-[1rem] font-bold">
            <Icon name="note" size={15} className="text-(--accent-read)" />
            {t('A period, written out')}
          </h2>

          <div className="flex gap-1.5">
            {(['day', 'week', 'month', 'year'] as Span[]).map((option) => (
              <button
                key={option}
                type="button"
                className={`btn btn-sm flex-1 ${span === option ? 'btn-primary' : 'btn-quiet'}`}
                onClick={() => setSpan(option)}
              >
                {t(SPAN_LABEL[option])}
              </button>
            ))}
          </div>

          {span === 'month' && (
            <div className="flex items-center gap-2">
              <button
                type="button"
                aria-label={t('Previous month')}
                className="btn btn-quiet btn-sm"
                onClick={() => setMonth((at) => addMonths(at, -1))}
              >
                ‹
              </button>
              <span className="flex-1 text-center text-[0.9rem] font-semibold tabular">
                {monthLabel(month, lang)}
              </span>
              <button
                type="button"
                aria-label={t('Next month')}
                className="btn btn-quiet btn-sm"
                onClick={() => setMonth((at) => addMonths(at, 1))}
              >
                ›
              </button>
            </div>
          )}

          <button
            type="button"
            className="btn btn-primary"
            disabled={writing}
            onClick={() => void makeReport()}
          >
            {writing ? t('Writing…') : t('Write it out')}
          </button>

          {report !== null && (
            <article className="flex flex-col gap-3 border-t border-border pt-3">
              <p className="text-[0.95rem] font-semibold">{report.summary}</p>

              <ul className="grid grid-cols-2 gap-1.5">
                {report.stats.map((stat) => (
                  <li key={stat.label} className="rounded-(--radius) bg-surface-2 px-2.5 py-2">
                    <span className="block text-[0.7rem] text-muted">{stat.label}</span>
                    <span className="block text-[0.95rem] font-bold tabular">{stat.value}</span>
                  </li>
                ))}
              </ul>

              {report.paragraphs.map((paragraph, index) => (
                <p key={index} className="text-[0.88rem] leading-relaxed text-muted">
                  {paragraph}
                </p>
              ))}

              <p className="text-[0.7rem] text-muted">
                {report.source === 'model' ? t('worded by the model') : t('counted and worded by Shifter')}
              </p>
            </article>
          )}
        </section>
      </div>
    </div>
  );
}

/** The blanks, one card each. */
function GapCards({ gaps, onAnswered }: { gaps: AssistantGap[]; onAnswered: (id: string) => void }) {
  const { t } = useI18n();
  const [values, setValues] = useState<Record<string, string>>({});
  const [saving, setSaving] = useState<string | null>(null);

  if (gaps.length === 0) return null;

  const answer = async (gap: AssistantGap) => {
    const raw = values[gap.id];

    if (raw === undefined || raw.trim() === '') return;

    setSaving(gap.id);

    try {
      await assistantApi.answerGap(gap.kind, gap.date, gap.shift_id, Number(raw));
      onAnswered(gap.id);
    } finally {
      setSaving(null);
    }
  };

  return (
    <section className="card flex flex-col gap-3 p-4">
      <h2 className="flex items-center gap-2 text-[1rem] font-bold">
        <Icon name="target" size={15} className="text-(--accent-read)" />
        {t('Fill in the blanks')}
      </h2>
      <p className="field-hint">
        {t('Each answer lands straight on that day and makes every total truer.')}
      </p>

      {gaps.map((gap) => (
        <div key={gap.id} className="rounded-(--radius) border border-border p-3">
          <p className="text-[0.88rem]">{gap.question}</p>
          <div className="mt-2 flex gap-2">
            <input
              type="number"
              inputMode="decimal"
              min={0}
              className="field-input flex-1"
              placeholder="0"
              aria-label={gap.question}
              value={values[gap.id] ?? ''}
              onChange={(event) =>
                setValues((current) => ({ ...current, [gap.id]: event.target.value }))
              }
              onKeyDown={(event) => {
                if (event.key === 'Enter') void answer(gap);
              }}
            />
            <button
              type="button"
              className="btn btn-primary btn-sm"
              disabled={saving === gap.id}
              onClick={() => void answer(gap)}
            >
              <Icon name="check" size={12} />
              {t('Save')}
            </button>
          </div>
        </div>
      ))}
    </section>
  );
}

/**
 * Who words the answers, and what goes to them, said where the question is
 * typed: the question itself is the one thing here written freely, and it
 * goes out exactly as it was typed.
 */
function ModelNote({ consents }: { consents: Consents | null }) {
  const { t } = useI18n();

  if (consents === null) return null;

  const outside = consents.model_wording && consents.model_available;

  return (
    <p className="text-[0.74rem] leading-snug text-faint">
      {outside
        ? t('Answers and written-out periods are worded by Google Gemini, an outside model. It is sent your question exactly as typed, so leave out what you would not tell a stranger, and the period’s figures: earned, net, tax, deductions, tip-out, hours and earnings by place, the period before and the payout due. Places go under stand-ins, not by name.')
        : t('Answers are counted and worded by Shifter. Neither your questions nor your figures are sent to an outside service.')}{' '}
      {/* The privacy policy's link goes here once its text is written. */}
      <Link href="/account#outside" className="font-semibold text-(--accent-read) hover:underline">
        {t('Outside services')}
      </Link>
    </p>
  );
}
