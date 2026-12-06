'use client';

import Link from 'next/link';
import { useEffect, useState } from 'react';

import { Brief, BriefBlock, briefApi } from '@/lib/api/brief';
import { useI18n } from '@/lib/i18n';
import { briefWordsShown, maskIf } from '@/lib/settings/mask';
import { moneyQuery } from '@/lib/settings/money-params';
import { useSettings } from '@/lib/settings/store';

/** The day in words, under the calendar where the page used to trail off. */
export function DailyBrief() {
  const { t, lang } = useI18n();
  // The sums arrive inside the server's sentences, out of the formatters'
  // reach, so the eye is applied to the words here.
  const shut = useSettings((state) => state.settings.hideAmounts);
  const mark = useSettings((state) => state.settings.currency);
  // How the page writes money, so the sentences write it the same way. A
  // change of it fetches the sentences again, as a change of language does.
  const money = useSettings((state) => moneyQuery(state.settings));
  const [brief, setBrief] = useState<Brief | null>(null);
  const [blocks, setBlocks] = useState<BriefBlock[]>([]);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    void briefApi
      .today(lang, money)
      .then(setBrief)
      .catch(() => setFailed(true));

    // The blocks are ours in full; the paragraph above them may be the
    // model's. They load apart so one being slow never hides the other.
    void briefApi
      .page(lang, money)
      .then((page) => setBlocks(page.blocks))
      .catch(() => undefined);
    // The sentences are written on the server, so unlike the rest of the page
    // a language switch has to fetch them again rather than re-render them.
  }, [lang, money]);

  // Nothing came at all: a summary is a nicety, and its absence needs no apology.
  if (failed && blocks.length === 0) return null;

  return (
    <section className="card reveal relative overflow-hidden p-4">
      {/* A quiet wash so the card reads as commentary, not another table. */}
      <span
        aria-hidden
        className="pointer-events-none absolute -right-16 -top-16 h-44 w-44 rounded-full bg-(--accent-soft)"
      />

      {brief === null ? (
        // The paragraph is still on its way, or did not come: the blocks
        // below are drawn all the same.
        !failed && (
          <div aria-hidden className="relative">
            <span className="block h-4 w-40 animate-pulse rounded bg-surface-2" />
            <span className="mt-2 block h-3 w-full animate-pulse rounded bg-surface-2" />
            <span className="mt-1.5 block h-3 w-2/3 animate-pulse rounded bg-surface-2" />
          </div>
        )
      ) : (
        <>
          <header className="relative mb-1.5 flex items-baseline gap-2">
            <span className="text-[1.35rem] leading-none">{brief.mood ?? '💡'}</span>
            <h2 className="text-[1.02rem] font-bold leading-tight">{brief.headline}</h2>
            <span className="ml-auto flex-none text-[0.68rem] uppercase tracking-wide text-faint">
              {brief.source === 'model' ? t('written by AI') : t('daily summary')}
            </span>
          </header>

          {briefWordsShown(shut, brief.source) ? (
            <>
              <p className="relative text-[0.92rem] leading-relaxed text-muted">{maskIf(shut, brief.body, mark)}</p>

              {brief.tip !== null && (
                <p className="relative mt-2.5 rounded-(--radius) bg-surface-2/70 px-3 py-2 text-[0.88rem]">
                  <b className="text-(--accent-read)">{t('Today')}: </b>
                  {maskIf(shut, brief.tip, mark)}
                </p>
              )}
            </>
          ) : (
            <p className="relative text-[0.92rem] leading-relaxed text-muted">
              {t('The summary is hidden while amounts are: the model may write a sum in any shape.')}
            </p>
          )}
        </>
      )}

      {/* The commonest reaction to a sentence about your money is a question
          about it, so the way to ask one is on the card that prompted it. */}
      {blocks.length > 0 && (
        <div className="relative mt-3.5 grid gap-2.5 sm:grid-cols-2">
          {blocks.map((block) => (
            <section key={block.kind} className="rounded-(--radius) border border-border bg-surface-2/60 p-3">
              <h3 className="mb-1.5 flex items-center gap-1.5 text-[0.82rem] font-bold">
                <span aria-hidden className="text-[0.95rem] leading-none">
                  {block.emoji}
                </span>
                {block.title}
              </h3>

              <ul className="flex flex-col gap-1">
                {block.lines.map((line, index) => (
                  <li key={index} className="flex items-baseline justify-between gap-2 text-[0.84rem]">
                    <span
                      className={
                        line.tone === 'warn' ? 'text-warn-read' : line.tone === 'good' ? '' : 'text-muted'
                      }
                    >
                      {maskIf(shut, line.text, mark)}
                    </span>
                    {line.value !== null && (
                      <span
                        className={`flex-none font-bold tabular ${
                          line.tone === 'good' ? 'text-good-read' : line.tone === 'warn' ? 'text-warn-read' : ''
                        }`}
                      >
                        {maskIf(shut, line.value, mark)}
                      </span>
                    )}
                  </li>
                ))}
              </ul>

              {/* The observations are a sample; the full spread lives one
                  click away instead of being pasted here in twelve lines. */}
              {(block.kind === 'observations' || block.kind === 'month') && (
                <Link
                  href="/stats"
                  className="mt-1.5 inline-flex items-center gap-1 text-[0.78rem] font-semibold text-(--accent-read) hover:underline"
                >
                  {t(block.kind === 'month' ? 'The whole month, charted' : 'All the numbers behind this')}
                  <span aria-hidden>›</span>
                </Link>
              )}
            </section>
          ))}
        </div>
      )}

      {/* Who wrote the words and what they were written from, said under
          them every time rather than once in a settings page nobody opens. */}
      {brief !== null && (
        <p className="relative mt-3 text-[0.74rem] leading-snug text-faint">
          {brief.source === 'model'
            ? t('Worded by Google Gemini, an outside model. It was sent this month’s figures: earnings, shifts and hours, the goal and how far along, the forecast, the best day, the share of tips, the next payout, and when today’s shift is. Not the shift’s name, and not who you are.')
            : brief.model_wording === true
              ? t('Written by Shifter for now. With the outside model on, this month’s figures may go to Google Gemini to word the summary, and its words then take the place of these.')
              : t('Counted and written by Shifter. Nothing in this summary was sent to an outside service.')}{' '}
          <Link href="/account#outside" className="font-semibold text-(--accent-read) hover:underline">
            {t('Outside services')}
          </Link>
        </p>
      )}

      <Link
        href="/assistant"
        className="relative mt-2 inline-flex items-center gap-1 text-[0.85rem] font-semibold text-(--accent-read) hover:underline"
      >
        {t('Ask about this')}
        <span aria-hidden>›</span>
      </Link>
    </section>
  );
}
