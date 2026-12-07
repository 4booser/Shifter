'use client';

import Link from 'next/link';

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';

import { calendarApi } from '@/lib/api/calendar';
import { apiErrorMessage } from '@/lib/api/http';
import { addMonths, currentMonth, formatPeriod, keysBetween, todayKey } from '@/lib/calendar/calendar-date';
import { Payout, PayPeriodRow, Reconciliation } from '@/lib/calendar/models';
import { useI18n } from '@/lib/i18n';
import { Shell } from '@/components/layout/shell';
import { useReveal } from '@/lib/fx';
import { ExpensesPanel } from '@/components/dashboard/expenses-panel';
import { PapersPanel } from '@/components/dashboard/papers-panel';
import { TipJar } from '@/components/dashboard/tip-jar';
import { PayslipCheckModal } from '@/components/dashboard/payslip-check';
import { PayoutModal, PayoutPrefill } from '@/components/dashboard/modals/payout-modal';
import { PayoutLedger } from '@/components/dashboard/payout-ledger';
import { Alert, Money } from '@/components/ui/bits';
import { FlowMoney } from '@/components/ui/flow';
import { SkeletonRows } from '@/components/ui/skeleton';
import { Empty } from '@/components/ui/empty';
import { Icon } from '@/components/ui/icon';
import { useTitle } from '@/lib/use-title';
import { useMono } from '@/lib/mono/store';
import { wageCandidates } from '@/lib/mono/mono';

const MONTHS_BACK = 6;

/** What a square in a reliability strip is painted, and what that paint means. */
const STRIP_TONES: { key: string; label: string; colour: string }[] = [
  { key: 'paid', label: 'Paid', colour: 'var(--good)' },
  { key: 'partial', label: 'Advance paid', colour: 'var(--accent)' },
  { key: 'overdue', label: 'Late', colour: 'var(--warn)' },
  { key: 'short', label: 'Underpaid', colour: 'var(--danger)' },
  { key: 'other', label: 'Being worked or written off', colour: 'var(--surface-2)' },
];

function stripTone(row: PayPeriodRow): string {
  if (row.settled !== null) return 'other';
  if (row.status === 'paid' || row.status === 'over') return 'paid';
  if (row.status === 'short') return 'short';
  if (row.status === 'overdue') return 'overdue';
  if (row.status === 'partial') return 'partial';

  return 'other';
}

/** One empty list for every render before the data arrives, so the memos below keep their answers. */
const NO_PERIODS: PayPeriodRow[] = [];

const STATUS_LABEL: Record<PayPeriodRow['status'], string> = {
  open: 'Being worked',
  due: 'Expected',
  overdue: 'Late',
  partial: 'Advance paid',
  paid: 'Settled',
  short: 'Underpaid',
  over: 'Overpaid',
};

export default function PayoutsPage() {
  const hydrateBank = useMono((state) => state.hydrate);

  useEffect(() => {
    hydrateBank();
  }, [hydrateBank]);

  return (
    <Shell>
      <Payouts />
    </Shell>
  );
}

/** When money is due, from whom, and whether it arrived in full. */
function Payouts() {
  const { t, lang, n } = useI18n();

  useTitle('Payouts');
  const revealHost = useReveal<HTMLDivElement>();

  const [data, setData] = useState<Reconciliation | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [monthsBack, setMonthsBack] = useState(MONTHS_BACK);
  const [payoutOpen, setPayoutOpen] = useState(false);
  const [prefill, setPrefill] = useState<PayoutPrefill | null>(null);
  const [editing, setEditing] = useState<Payout | null>(null);
  const [ledger, setLedger] = useState<Payout[]>([]);
  const [checking, setChecking] = useState<{ locationId: number; on: string; stream: string } | null>(null);

  /** The stretch the page is about: as far back as the periods reach, and one month ahead. */
  const range = useMemo(() => {
    const now = currentMonth();
    const start = addMonths(now, -monthsBack);
    const ahead = addMonths(now, 2);
    const last = new Date(ahead.year, ahead.month - 1, 0);

    return {
      from: `${start.year}-${`${start.month}`.padStart(2, '0')}-01`,
      to: `${last.getFullYear()}-${`${last.getMonth() + 1}`.padStart(2, '0')}-${`${last.getDate()}`.padStart(2, '0')}`,
    };
  }, [monthsBack]);

  const load = useCallback(() => {
    const now = currentMonth();
    const start = addMonths(now, -monthsBack);
    // One month ahead, so a period being worked right now shows up as
    // something to expect rather than disappearing off the end.
    const ahead = addMonths(now, 2);
    const last = new Date(ahead.year, ahead.month - 1, 0);
    const to = `${last.getFullYear()}-${`${last.getMonth() + 1}`.padStart(2, '0')}-${`${last.getDate()}`.padStart(2, '0')}`;

    setLoading(true);

    const from = `${start.year}-${`${start.month}`.padStart(2, '0')}-01`;

    void calendarApi
      .schedule(from, to)
      .then(setData)
      .catch((caught) => setError(apiErrorMessage(caught)))
      .finally(() => setLoading(false));

    // The raw rows behind the reconciliation, for the ledger section.
    void calendarApi
      .payouts(from, to)
      .then(setLedger)
      .catch(() => setLedger([]));
  }, [monthsBack]);

  useEffect(load, [load]);

  const periods = data?.periods ?? NO_PERIODS;
  const shortfalls = data?.shortfalls ?? [];
  const unrecorded = data?.unrecorded ?? [];
  const upcoming = periods
    .filter(
      (row) =>
        row.status === 'due' ||
        row.status === 'overdue' ||
        row.status === 'partial' ||
        row.status === 'open',
    )
    .sort((a, b) => a.due_on.localeCompare(b.due_on));
  const settled = periods.filter((row) => row.status === 'paid' || row.status === 'short' || row.status === 'over');

  /** How long until the next money, and how much lands that day. */
  const nextDue = useMemo(() => {
    const today = todayKey();
    const ahead = periods
      .filter((row) => row.paid === 0 && row.due_on >= today && row.expected > 0)
      .sort((a, b) => a.due_on.localeCompare(b.due_on));

    if (ahead.length === 0) return null;

    const next = ahead[0];
    const sameDay = ahead.filter((row) => row.due_on === next.due_on);

    return {
      days: keysBetween(today, next.due_on).length - 1,
      due: next.due_on,
      amount: sameDay.reduce((sum, row) => sum + row.expected, 0),
      where: sameDay.length,
    };
  }, [periods]);

  /** Every settled period as one square, grouped by place and payment. */
  const reliability = useMemo(() => {
    const done = periods.filter((row) => row.status !== 'open');

    if (done.length < 3) return [];

    const groups = new Map<string, { name: string; stream: PayPeriodRow['stream']; rows: PayPeriodRow[] }>();

    for (const row of done) {
      const key = `${row.location_id}:${row.stream}`;
      const group = groups.get(key) ?? { name: row.location_name, stream: row.stream, rows: [] };

      group.rows.push(row);
      groups.set(key, group);
    }

    return [...groups.values()]
      .filter((group) => group.rows.length >= 3)
      .map((group) => {
        const rows = [...group.rows].sort((a, b) => a.period_from.localeCompare(b.period_from));
        const clean = rows.filter((row) => row.status === 'paid' || row.status === 'over').length;

        return { ...group, rows, onTime: Math.round((clean / rows.length) * 100) };
      });
  }, [periods]);

  // The key names only what the strips above it actually contain.
  const shownTones = useMemo(
    () => new Set(reliability.flatMap((group) => group.rows.map(stripTone))),
    [reliability],
  );

  const label = (key: string) =>
    new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'short' }).format(new Date(`${key}T00:00:00`));

  /** A sentence that ends on a date: «с 1 окт.» already has its full stop, and a second one read as «..». */
  const sentenceEnd = (text: string) => (text.endsWith('.') ? text : `${text}.`);

  /** "in 3 days" / "5 days late" — a bare date needs mental arithmetic. */
  const relative = (row: PayPeriodRow) => {
    if (row.days_late > 0) return `${n(row.days_late, 'days')} ${t('late')}`;

    const days = Math.round(
      (new Date(`${row.due_on}T00:00:00`).getTime() - new Date(`${todayKey()}T00:00:00`).getTime()) / 86_400_000,
    );

    if (days === 0) return t('today');
    if (days < 0) return label(row.due_on);

    return `${t('in')} ${n(days, 'days')}`;
  };

  const streamChip = (row: { stream: PayPeriodRow['stream'] }) =>
    row.stream === 'commission' ? t('Commission') : row.stream === 'wage' ? t('Wage') : null;

  /** Draws the line, or lifts it. Either way the schedule is re-read. */
  const settle = (row: PayPeriodRow, kind: 'paid' | 'written-off' | null) => {
    void calendarApi
      .settlePeriod(row.location_id, row.period_from, row.stream, kind, null)
      .then(load)
      .catch((caught) => setError(apiErrorMessage(caught)));
  };

  const record = (row: PayPeriodRow) => {
    setPrefill({ locationId: row.location_id, from: row.period_from, to: row.period_to, expected: row.expected, stream: row.stream });
    setEditing(null);
    setPayoutOpen(true);
  };

  return (
    <div ref={revealHost} className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center gap-2">
        <h1 className="text-[1.3rem] font-bold tracking-tight">{t('Payouts')}</h1>
        <button
          type="button"
          className="btn btn-primary btn-sm ml-auto"
          onClick={() => {
            setPrefill(null);
            setEditing(null);
            setPayoutOpen(true);
          }}
        >
          <Icon name="plus" size={13} />
          {t('Record a payment')}
        </button>
      </div>

      {error && <Alert onDismiss={() => setError(null)}>{error}</Alert>}

      {/* ==== Next money in ==== */}
      {nextDue !== null && (
        <section className="card reveal flex flex-wrap items-center gap-x-6 gap-y-1 p-4">
          <div>
            <span className="field-hint block">{t('Next money in')}</span>
            <FlowMoney value={nextDue.amount} className="text-[1.6rem] font-bold text-good-read" />
          </div>
          <p className="text-[0.9rem] text-muted">
            {nextDue.days === 0 ? t('today') : nextDue.days === 1 ? t('tomorrow') : `${t('in')} ${n(nextDue.days, 'days')}`} ·{' '}
            {label(nextDue.due)}
            {nextDue.where > 1 && <> · {nextDue.where} {t('payments')}</>}
          </p>
        </section>
      )}

      {/* ==== Shortfall detector, first: the only thing worth acting on today ==== */}
      {shortfalls.map((shortfall) => (
        <section key={`${shortfall.location_id}-${shortfall.stream}`} className="card reveal !border-danger/40 !bg-(--danger-soft) p-4">
          <h2 className="mb-1 flex items-center gap-2 font-bold text-danger-read">
            <Icon name="flame" size={16} />
            {shortfall.kind === 'unpaid' ? t('Payments have stopped') : t('Underpaid repeatedly')}
          </h2>
          <p className="text-[0.9rem]">
            <strong>{shortfall.location_name}</strong>
            {streamChip(shortfall) && <span className="chip mx-1.5">{streamChip(shortfall)}</span>}{' '}
            {shortfall.kind === 'unpaid' ? t('has paid nothing for') : t('has paid short')}{' '}
            <strong>{n(shortfall.periods, 'periods')}</strong> {t('in a row')}, {t('since')} {sentenceEnd(label(shortfall.since))}
          </p>
          <p className="mt-1 text-[1.2rem] font-bold text-danger-read">
            {t('You are owed')} <Money value={shortfall.total_short} />
          </p>
          <p className="field-hint">{t('Broken down by period below. Take the dates and amounts to whoever does the payroll.')}</p>
        </section>
      ))}

      {/* A place nothing has ever been recorded from: nothing to accuse it of yet, only payments to write down. */}
      {unrecorded.map((place) => (
        <section key={`unrecorded-${place.location_id}-${place.stream}`} className="card reveal p-4">
          <h2 className="mb-1 flex items-center gap-2 font-bold">
            <Icon name="wallet" size={16} />
            {t('No payments recorded yet')}
          </h2>
          <p className="text-[0.9rem]">
            {t('Payments from')} <strong>{place.location_name}</strong>
            {streamChip(place) && <span className="chip mx-1.5">{streamChip(place)}</span>}{' '}
            {t('are not recorded yet — record them and we will check them.')}
          </p>
        </section>
      ))}

      {/* ==== KPI ==== */}
      <div className="grid grid-cols-2 gap-3 md:grid-cols-3">
        <div className="card reveal p-3">
          <span className="field-hint block">
            {(data?.overdue ?? 0) === (data?.awaited ?? 0) && (data?.awaited ?? 0) > 0
              ? t('Awaited — all of it late')
              : t('Awaited')}
          </span>
          <FlowMoney
            value={data?.awaited ?? 0}
            className={`text-[1.25rem] font-bold ${
              (data?.overdue ?? 0) === (data?.awaited ?? 0) && (data?.awaited ?? 0) > 0 ? 'text-danger-read' : ''
            }`}
          />
        </div>
        {/* The twin tile only earns its spot when it says something new. */}
        {(data?.overdue ?? 0) !== (data?.awaited ?? 0) && (
          <div className="card reveal p-3">
            <span className="field-hint block">{t('Of that, late')}</span>
            <FlowMoney value={data?.overdue ?? 0} className={`text-[1.25rem] font-bold ${(data?.overdue ?? 0) > 0 ? 'text-danger-read' : ''}`} />
          </div>
        )}
        <div className="card reveal p-3">
          <span className="field-hint block">{t('Gone missing')}</span>
          <FlowMoney
            // A shortfall somebody has drawn a line under is not still owed:
            // leaving it in this figure is the nagging the line exists to stop.
            value={periods
              .filter((row) => row.settled === null && row.status === 'short')
              .reduce((total, row) => total + (row.expected - row.paid), 0)}
            className="text-[1.25rem] font-bold"
          />
        </div>
      </div>

      {/* ==== Reliability strips ==== */}
      {reliability.length > 0 && (
        <section className="card reveal p-4">
          <h2 className="mb-2 text-[0.98rem] font-bold">{t('How each place has paid')}</h2>
          <div className="flex flex-col gap-2.5">
            {reliability.map((group) => (
              <div key={`${group.name}-${group.stream}`}>
                <p className="mb-1 flex items-center gap-2 text-[0.85rem]">
                  <strong>{group.name}</strong>
                  {streamChip(group) && <span className="chip">{streamChip(group)}</span>}
                  <span className="field-hint">{group.onTime}% {t('on time')}</span>
                </p>
                <div className="flex flex-wrap gap-1">
                  {group.rows.map((row) => (
                    <span
                      key={row.period_from + row.stream}
                      title={`${formatPeriod(row.period_from, row.period_to, lang)} — ${t(STATUS_LABEL[row.status])}`}
                      className="h-3.5 w-3.5 rounded"
                      style={{
                        background: STRIP_TONES.find((tone) => tone.key === stripTone(row))!.colour,
                      }}
                    />
                  ))}
                </div>
              </div>
            ))}
          </div>

          <p className="mt-2.5 flex flex-wrap items-center gap-x-3 gap-y-1 border-t border-border pt-2.5 text-[0.76rem] text-muted">
            {STRIP_TONES.filter((tone) => shownTones.has(tone.key)).map((tone) => (
              <span key={tone.key} className="flex items-center gap-1.5">
                <span className="h-2.5 w-2.5 flex-none rounded" style={{ background: tone.colour }} />
                {t(tone.label)}
              </span>
            ))}
          </p>
        </section>
      )}

      {/* ==== Upcoming ==== */}
      <section className="card reveal p-4">
        <h2 className="mb-2 text-[0.98rem] font-bold">{t('Expected')}</h2>
        {loading ? (
          <SkeletonRows rows={3} height="2.75rem" />
        ) : upcoming.length === 0 ? (
          <Empty
            icon="wallet"
            title={t('Nothing on the way yet')}
            action={{ label: t('Set up a place'), href: '/dashboard' }}
          >
            {t('Tell a place when it pays and this page starts checking: what is owed, what is late, and whether what arrived matches what was worked.')}
          </Empty>
        ) : (
          <ul className="flex flex-col gap-1.5">
            {upcoming.map((row) => (
              <PeriodRow key={`${row.location_id}-${row.period_from}-${row.stream}`} row={row} onRecord={record} onSettle={settle} onCheck={(row) => setChecking({ locationId: row.location_id, on: row.period_from, stream: row.stream })} relative={relative} streamChip={streamChip} />
            ))}
          </ul>
        )}
      </section>

      {/* ==== Settled ==== */}
      {settled.length > 0 && (
        <section className="card reveal p-4">
          <h2 className="mb-2 text-[0.98rem] font-bold">{t('Settled')}</h2>
          <ul className="flex flex-col gap-1.5">
            {settled.map((row) => (
              <PeriodRow key={`${row.location_id}-${row.period_from}-${row.stream}`} row={row} onRecord={record} onSettle={settle} onCheck={(row) => setChecking({ locationId: row.location_id, on: row.period_from, stream: row.stream })} relative={relative} streamChip={streamChip} />
            ))}
          </ul>
          <button type="button" className="btn btn-quiet btn-sm mt-2" onClick={() => setMonthsBack((months) => months + 6)}>
            {t('Show earlier periods')}
          </button>
        </section>
      )}

      <PayslipCheckModal
        open={checking !== null}
        locationId={checking?.locationId ?? null}
        on={checking?.on ?? ''}
        stream={checking?.stream ?? 'all'}
        onClose={() => setChecking(null)}
      />

      {/* ==== What the work cost ==== */}
      {/* The one page somebody can hand to a person who does not have the
          app — which is where every argument about a wage eventually goes. */}
      <p className="field-hint">
        <Link className="text-(--accent-read) mr-3" href="/contract">
          {t('Questions to ask before you sign')}
        </Link>
        <Link className="text-(--accent-read)" href="/payslip">
          {t('Payslip for a period')} ›
        </Link>
      </p>

      <ExpensesPanel from={range.from} to={range.to} onChanged={load} />

      {/* Beside the expenses, because this is the page where money arriving
          and money leaving are thought about in the same breath. */}
      <TipJar />

      {/* The papers desk lives with the money pages: a statement is a payout
          question, not a settings question. */}
      <PayoutLedger
        payouts={ledger}
        onEdit={(payout) => {
          setEditing(payout);
          setPrefill(null);
          setPayoutOpen(true);
        }}
        onChanged={load}
      />

      <PapersPanel />

      <PayoutModal
        open={payoutOpen}
        prefill={prefill}
        editing={editing}
        onClose={() => {
          setPayoutOpen(false);
          setEditing(null);
        }}
        onSaved={load}
      />
    </div>
  );
}

function PeriodRow({
  row,
  onRecord,
  onSettle,
  onCheck,
  relative,
  streamChip,
}: {
  row: PayPeriodRow;
  onRecord: (row: PayPeriodRow) => void;
  onSettle: (row: PayPeriodRow, kind: 'paid' | 'written-off' | null) => void;
  onCheck: (row: PayPeriodRow) => void;
  relative: (row: PayPeriodRow) => string;
  streamChip: (row: { stream: PayPeriodRow['stream'] }) => string | null;
}) {
  const { t, lang } = useI18n();
  const [menuFor, setMenuFor] = useState<string | null>(null);
  const menuHost = useRef<HTMLSpanElement>(null);
  const rowKey = `${row.location_id}:${row.period_from}:${row.stream}`;

  // An open menu closes the way every menu on the platform does: a click
  // anywhere else, or Escape. Without this it sat open until the next toggle.
  useEffect(() => {
    if (menuFor === null) return;

    const away = (event: PointerEvent) => {
      if (menuHost.current !== null && !menuHost.current.contains(event.target as Node)) {
        setMenuFor(null);
      }
    };
    const key = (event: KeyboardEvent) => {
      if (event.key === 'Escape') setMenuFor(null);
    };

    document.addEventListener('pointerdown', away);
    document.addEventListener('keydown', key);

    return () => {
      document.removeEventListener('pointerdown', away);
      document.removeEventListener('keydown', key);
    };
  }, [menuFor]);

  // A shortfall somebody has finished arguing about: still short, no longer chased.
  const chaseable = row.settled === null && (row.status === 'short' || row.status === 'overdue');

  // The statement's side of the story, where a bank is connected: one credit near the due day and near the amount…
  const bankItems = useMono((state) => state.items);
  const landed = useMemo(() => {
    if (bankItems.length === 0) return null;
    if (row.settled !== null || row.expected <= row.paid || row.stream === 'commission') return null;

    const [candidate] = wageCandidates(
      bankItems,
      {
        locationId: row.location_id,
        locationName: row.location_name,
        periodFrom: row.period_from,
        periodTo: row.period_to,
        amount: row.expected - row.paid,
        due: row.due_on,
      },
      [],
    );

    if (candidate === undefined || Math.abs(candidate.difference) > 0.15) return null;

    return candidate;
  }, [bankItems, row]);

  const tone =
    row.status === 'short' || row.status === 'overdue'
      ? 'border-danger/40'
      : row.status === 'paid' || row.status === 'over'
        ? 'border-good/30'
        : 'border-border';

  return (
    <li className={`flex flex-wrap items-center gap-x-3 gap-y-1 rounded-(--radius) border px-3 py-2 ${tone}`}>
      <span className="h-2.5 w-2.5 flex-none rounded-full" style={{ background: row.colour }} />
      {/* A floor under the words. With none, the figure and the buttons took the
          row and left the text twenty pixels: «Кофейня на Прорезной» stood one
          word to a line, and an overdue row on a phone was 276px tall. Now on a
          narrow row the figure and the buttons give way to a line of their own. */}
      <span className="min-w-[min(12.5rem,100%)] flex-1" data-testid="period-text">
        <span className="flex flex-wrap items-center gap-1.5 text-[0.88rem] font-medium">
          {row.location_name}
          {streamChip(row) && <span className="chip">{streamChip(row)}</span>}
          <span
            className={`chip ${
              row.settled !== null
                ? 'text-muted'
                : row.status === 'short' || row.status === 'overdue'
                  ? 'chip-danger'
                  : row.status === 'paid' || row.status === 'over'
                    ? 'chip-good'
                    : ''
            }`}
          >
            {t(STATUS_LABEL[row.status])}
          </span>
          {row.settled !== null && (
            <span className="chip text-muted">
              {t(row.settled === 'paid' ? 'Settled off the books' : 'Written off')}
            </span>
          )}
          {landed !== null && (
            <Link href="/bank" className="chip chip-good" title={t('A credit near this amount landed near the due day — the bank page can match it properly.')}>
              {t('on the card?')} +<Money value={landed.total} />
            </Link>
          )}
        </span>
        <span className="field-hint tabular">
          {formatPeriod(row.period_from, row.period_to, lang)} · {relative(row)}
        </span>
      </span>

      <span className="text-right">
        <Money value={row.expected} className="block text-[0.95rem] font-bold" />
        {row.status === 'partial' ? (
          <span className="field-hint tabular block">
            {t('Advance')} <Money value={row.paid_advance} /> · {t('left')}{' '}
            <Money value={row.expected - row.paid} />
          </span>
        ) : (
          row.paid > 0 &&
          row.difference !== 0 && (
            <span className={`text-[0.78rem] tabular ${row.difference < 0 ? 'text-danger-read' : 'text-good-read'}`}>
              {row.difference < 0 ? '−' : '+'}
              <Money value={Math.abs(row.difference)} />
            </span>
          )
        )}
      </span>

      {/* The actions keep together, so on a phone «···» does not end up on a third line of its own. */}
      <span className="ml-auto flex items-center gap-x-3 empty:hidden">
        {(row.status === 'due' || row.status === 'overdue' || row.status === 'partial') && (
          <button type="button" className="btn btn-sm" onClick={() => onRecord(row)}>
            {t('Record')}
          </button>
        )}

        {/* Not only on a short period: the point is to find the line that is wrong, and a period that adds up to the… */}
        {row.location_id > 0 && (
          <button type="button" className="btn btn-quiet btn-sm" onClick={() => onCheck(row)}>
            {t('Check')}
          </button>
        )}

        {/* Closing moves live behind one dot-menu: the audit counted four
            text buttons per row shouting over the figures. */}
        {(chaseable || row.settled !== null) && (
          <span ref={menuHost} className="relative">
            <button
              type="button"
              className="btn btn-quiet btn-sm !px-2"
              aria-label={t('Close the question')}
              onClick={() => setMenuFor(menuFor === rowKey ? null : rowKey)}
            >
              ···
            </button>
            {menuFor === rowKey && (
              <span className="absolute right-0 top-full z-20 mt-1 flex w-52 flex-col rounded-(--radius) border border-border bg-surface p-1 shadow-lg">
                {chaseable && (
                  <>
                    <button type="button" className="btn btn-quiet btn-sm justify-start" onClick={() => { setMenuFor(null); onSettle(row, 'paid'); }}>
                      {t('Got it in cash')}
                    </button>
                    <button type="button" className="btn btn-quiet btn-sm justify-start !text-danger-read" onClick={() => { setMenuFor(null); onSettle(row, 'written-off'); }}>
                      {t('Let it go')}
                    </button>
                  </>
                )}
                {row.settled !== null && (
                  <button type="button" className="btn btn-quiet btn-sm justify-start" onClick={() => { setMenuFor(null); onSettle(row, null); }}>
                    {t('Chase it again')}
                  </button>
                )}
              </span>
            )}
          </span>
        )}
      </span>
    </li>
  );
}
