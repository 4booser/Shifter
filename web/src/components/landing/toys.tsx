'use client';

import { useEffect, useMemo, useRef, useState } from 'react';

import { useSay } from '@/components/landing/words';

/** The bank tab's forecast, as a toy: a balance line that has already happened, then the dashed guess of where… */
export function BankForecastDemo() {
  const { say, uah: UAH } = useSay();
  const [salaryDay, setSalaryDay] = useState(10);
  const [rent, setRent] = useState(9000);

  const { past, future, rentAt, thinnest, crosses } = useMemo(() => {
    // Fourteen days behind us, sixteen ahead.
    const start = 12400;
    const wobble = [0, -420, -180, -640, -90, -380, -720, -150, -410, -260, -580, -120, -350, -290];
    const pastPoints: number[] = [];
    let level = start;

    for (const w of wobble) {
      level += w;
      pastPoints.push(level);
    }

    const usual = 340;
    const futurePoints: number[] = [level];
    let f = level;
    let thin = level;
    let thinAt = 0;

    for (let day = 1; day <= 16; day += 1) {
      f -= usual;

      if (day === 4) f -= rent;
      if (day === salaryDay) f += 14800;

      futurePoints.push(f);

      if (f < thin) {
        thin = f;
        thinAt = day;
      }
    }

    return {
      past: pastPoints,
      future: futurePoints,
      rentAt: 4,
      thinnest: { value: thin, at: thinAt },
      crosses: thin < 0,
    };
  }, [salaryDay, rent]);

  const all = [...past, ...future.slice(1)];
  const min = Math.min(...all, 0);
  const max = Math.max(...all);
  const W = 560;
  const H = 150;
  const x = (i: number) => (i / (all.length - 1)) * W;
  const y = (v: number) => H - ((v - min) / (max - min)) * (H - 16) - 8;

  const pastPath = past.map((v, i) => `${i === 0 ? 'M' : 'L'}${x(i).toFixed(1)},${y(v).toFixed(1)}`).join(' ');
  const futurePath = future
    .map((v, i) => `${i === 0 ? 'M' : 'L'}${x(past.length - 1 + i).toFixed(1)},${y(v).toFixed(1)}`)
    .join(' ');

  return (
    <div className="card min-w-0 !p-5 text-left">
      <p className="mb-1 text-[0.8rem] font-bold uppercase tracking-wider text-faint">{say('«Bank» tab · demo')}</p>
      <h3 className="mb-1 text-[1.05rem] font-bold">{say('Until the next money')}</h3>
      <p className="mb-3 text-[0.85rem] text-muted">
        {say('The solid line has already happened. The dashed one is a forecast, and it is drawn as a forecast.')}
      </p>

      <svg viewBox={`0 0 ${W} ${H}`} className="w-full" role="img" aria-label={say('Balance chart: the past as a solid line, the forecast dashed')}>
        {/* the zero line only matters when threatened */}
        {crosses && (
          <line x1="0" y1={y(0)} x2={W} y2={y(0)} stroke="var(--danger)" strokeOpacity="0.5" strokeDasharray="2 4" />
        )}
        <path d={pastPath} fill="none" stroke="var(--accent)" strokeWidth="2.5" strokeLinecap="round" />
        <path d={futurePath} fill="none" stroke="var(--accent)" strokeWidth="2" strokeDasharray="5 6" strokeLinecap="round" opacity="0.75" />
        {/* rent: a warning dot; payday: a good one */}
        <circle cx={x(past.length - 1 + rentAt)} cy={y(future[rentAt])} r="4.5" fill="var(--warn)" />
        <circle cx={x(past.length - 1 + salaryDay)} cy={y(future[salaryDay])} r="4.5" fill="var(--good)" />
        <circle cx={x(past.length - 1)} cy={y(past[past.length - 1])} r="4" fill="var(--accent)" />
      </svg>

      <p className={`mt-2 text-[0.9rem] font-semibold tabular ${crosses ? 'text-danger-read' : ''}`}>
        {crosses
          ? say('You will not make it: the low point is {sum} — move the wage closer').replace('{sum}', UAH(thinnest.value))
          : say('The thinnest point is {sum}, you make it').replace('{sum}', UAH(thinnest.value))}
      </p>

      <div className="mt-3 grid gap-3 sm:grid-cols-2">
        <label className="text-[0.8rem] font-semibold text-muted">
          {say('Wage in {n} d.').replace('{n}', String(salaryDay))}
          <input
            type="range"
            min={2}
            max={16}
            value={salaryDay}
            className="mt-1 w-full accent-(--accent)"
            onChange={(event) => setSalaryDay(Number(event.target.value))}
          />
        </label>
        <label className="text-[0.8rem] font-semibold text-muted">
          {say('Rent {sum}').replace('{sum}', UAH(rent))}
          <input
            type="range"
            min={4000}
            max={13000}
            step={500}
            value={rent}
            className="mt-1 w-full accent-(--accent)"
            onChange={(event) => setRent(Number(event.target.value))}
          />
        </label>
      </div>

      <p className="field-hint mt-2">
        {say(
          'In the real tab all of this comes from the monobank statement. The token never leaves your browser: it is never sent to the server at all.',
        )}
      </p>
    </div>
  );
}

/** The papers desk, as a receipt that prints itself line by line. */
const LINES = [
  ['SHIFTER · INCOME STATEMENT', ''],
  ["compiled from the owner's records", ''],
  ['--------------------------------', ''],
  ['June · 14 shifts · 118 h', '21 360'],
  ['July · 16 shifts · 134 h', '24 180'],
  ['August · 15 shifts · 126 h', '23 940'],
  ['--------------------------------', ''],
  ['TOTAL EARNED', '69 480'],
  ['tips among it', '11 220'],
  ['paid into the account', '58 260'],
  ['--------------------------------', ''],
  ['PDF · CSV for the accountant · the whole zip', ''],
] as const;

export function ReceiptDemo() {
  const { say } = useSay();

  const [printed, setPrinted] = useState(0);
  const [run, setRun] = useState(0);
  const host = useRef<HTMLDivElement>(null);

  // Prints when it scrolls into view, one line at a time — and can be
  // reprinted, because a receipt that only prints once is a screenshot.
  useEffect(() => {
    const node = host.current;

    if (node === null) return;

    const seen = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting)) {
        setRun((r) => (r === 0 ? 1 : r));
        seen.disconnect();
      }
    }, { threshold: 0.4 });

    seen.observe(node);

    return () => seen.disconnect();
  }, []);

  useEffect(() => {
    if (run === 0) return;

    setPrinted(0);

    const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

    if (reduced) {
      setPrinted(LINES.length);

      return;
    }

    const timer = setInterval(
      () => setPrinted((count) => (count >= LINES.length ? count : count + 1)),
      170,
    );

    return () => clearInterval(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [run]);

  return (
    <div ref={host} className="card min-w-0 !p-5 text-left">
      <p className="mb-1 text-[0.8rem] font-bold uppercase tracking-wider text-faint">{say('Papers · demo')}</p>
      <h3 className="mb-1 text-[1.05rem] font-bold">{say('The statement prints from your shifts')}</h3>
      <p className="mb-3 text-[0.85rem] text-muted">
        {say('PDF for the bank, CSV for the accountant, a zip of the whole account — from the same records as the calendar.')}
      </p>

      <div className="mx-auto max-w-xs rounded-[4px] border border-border bg-surface px-4 pb-5 pt-4 font-mono text-[0.74rem] leading-relaxed shadow-(--shadow-lg) [mask-image:linear-gradient(black_calc(100%-8px),transparent)]">
        {LINES.slice(0, printed).map(([left, right], index) => (
          <p key={index} className="flex justify-between gap-3 whitespace-nowrap">
            <span className={index === 0 ? 'font-bold' : index === 1 ? 'text-muted' : ''}>{say(left)}</span>
            {right !== '' && <span className="font-bold tabular">{right}</span>}
          </p>
        ))}
        {printed < LINES.length && <p className="animate-pulse text-faint">▌</p>}
      </div>

      <button
        type="button"
        className="btn btn-quiet btn-sm mt-3"
        onClick={() => setRun((r) => r + 1)}
      >
        {say('⎙ Print again')}
      </button>

      <p className="field-hint mt-2">
        {say(
          "The first line of the real statement is honest: «compiled from the owner's records». Paper that pretends otherwise is worth less.",
        )}
      </p>
    </div>
  );
}
