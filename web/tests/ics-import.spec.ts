import { readFileSync } from 'node:fs';

import { describe, expect, it } from 'vitest';

import { readIcs, splitAtToday } from '@/lib/import/ics';

const wrap = (body: string) =>
  `BEGIN:VCALENDAR\r\nVERSION:2.0\r\n${body}\r\nEND:VCALENDAR`;

const event = (lines: string[]) =>
  `BEGIN:VEVENT\r\n${lines.join('\r\n')}\r\nEND:VEVENT`;

describe('the small ICS reader', () => {
  it('reads a plain timed event with a folded summary', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Смена в ба\r\n ре',
      'DTSTART;TZID=Europe/Kyiv:20260901T160000',
      'DTEND;TZID=Europe/Kyiv:20260902T020000',
    ])), { today: '2026-09-01' });

    expect(read.occurrences).toEqual([
      { summary: 'Смена в баре', date: '2026-09-01', start: '16:00', end: '02:00' },
    ]);
    expect(read.unparsed).toEqual([]);
  });

  it('keeps an all-day event as a date without times', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Выходной',
      'DTSTART;VALUE=DATE:20260905',
    ])), { today: '2026-09-01' });

    expect(read.occurrences[0]).toEqual({
      summary: 'Выходной', date: '2026-09-05', start: null, end: null,
    });
  });

  it('unrolls a weekly rule with BYDAY and UNTIL', () => {
    // Tuesdays and Thursdays for two weeks, starting Tuesday the 1st.
    const read = readIcs(wrap(event([
      'SUMMARY:Английский',
      'DTSTART;TZID=Europe/Kyiv:20260901T190000',
      'DTEND;TZID=Europe/Kyiv:20260901T203000',
      'RRULE:FREQ=WEEKLY;BYDAY=TU,TH;UNTIL=20260910T000000',
    ])), { today: '2026-09-01' });

    expect(read.occurrences.map((o) => o.date)).toEqual([
      '2026-09-01', '2026-09-03', '2026-09-08', '2026-09-10',
    ]);
    expect(read.occurrences[0].start).toBe('19:00');
  });

  it('counts the weeks of an every-other-week rule from the week start, Monday unless WKST says otherwise', () => {
    // From Wednesday the 2nd, Mondays and Wednesdays every other week: the
    // Monday of the first week is before the start, the next one is the 14th.
    const monday = readIcs(wrap(event([
      'SUMMARY:Склад',
      'DTSTART;TZID=Europe/Kyiv:20260902T090000',
      'DTEND;TZID=Europe/Kyiv:20260902T180000',
      'RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=4',
    ])), { today: '2026-09-01' });

    expect(monday.occurrences.map((o) => o.date)).toEqual([
      '2026-09-02', '2026-09-14', '2026-09-16', '2026-09-28',
    ]);

    // Weeks from Sunday: Monday the 7th and Sunday the 13th fall in
    // different weeks, and the 13th is in an off one.
    const sunday = readIcs(wrap(event([
      'SUMMARY:Склад',
      'DTSTART;TZID=Europe/Kyiv:20260907T090000',
      'DTEND;TZID=Europe/Kyiv:20260907T180000',
      'RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=SU,MO;WKST=SU;COUNT=4',
    ])), { today: '2026-09-01' });

    expect(sunday.occurrences.map((o) => o.date)).toEqual([
      '2026-09-07', '2026-09-20', '2026-09-21', '2026-10-04',
    ]);
  });

  it('unrolls a daily rule with COUNT', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Заезд',
      'DTSTART:20260901T100000',
      'RRULE:FREQ=DAILY;COUNT=3',
    ])), { today: '2026-09-01' });

    expect(read.occurrences.map((o) => o.date)).toEqual([
      '2026-09-01', '2026-09-02', '2026-09-03',
    ]);
  });

  it('refuses a monthly rule out loud instead of guessing', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Зарплата',
      'DTSTART:20260901T100000',
      'RRULE:FREQ=MONTHLY;BYMONTHDAY=1',
    ])));

    expect(read.occurrences).toEqual([]);
    expect(read.unparsed).toEqual(['Зарплата']);
  });

  it('caps an endless weekly rule at the horizon, not at infinity', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Вечная',
      'DTSTART:20260901T100000',
      'RRULE:FREQ=WEEKLY',
    ])), { today: '2026-09-01', aheadDays: 28 });

    // Start day plus four more weeks inside the 28-day horizon.
    expect(read.occurrences.length).toBe(5);
    // And it is said that the series goes on past what is shown.
    expect(read.clipped).toEqual(['Вечная']);
  });

  it('lays an endless series entered two years ago over the months around today', () => {
    // A weekly shift put in Google in October 2024 and still going. Laid out
    // from its first date with a horizon counted from there, it came out as
    // October 2024 to February 2025 and nothing this month.
    const read = readIcs(wrap(event([
      'SUMMARY:Бар',
      'DTSTART;TZID=Europe/Kyiv:20241007T180000',
      'DTEND;TZID=Europe/Kyiv:20241008T020000',
      'RRULE:FREQ=WEEKLY;BYDAY=MO,FR',
    ])), { today: '2026-12-03' });

    const dates = read.occurrences.map((o) => o.date);

    expect(dates[0]).toBe('2026-11-02');
    expect(dates.at(-1)).toBe('2027-04-02');
    expect(dates.every((date) => date >= '2026-11-02' && date <= '2027-04-02')).toBe(true);
    expect(dates).toContain('2026-12-04');
    expect(dates).toContain('2026-12-07');
    expect(read.window).toEqual({ from: '2026-11-02', to: '2027-04-02' });
    // It goes on past April, and it began long before November: both said.
    expect(read.clipped).toEqual(['Бар']);
    expect(read.older).toBe(1);
  });

  it('keeps a long series with an end near today, and says what it left out', () => {
    // A daily series over two years used to stop at its 200th date, in July,
    // and a weekly one at about the thousandth day: only the past came in,
    // and nothing said so.
    const daily = readIcs(wrap(event([
      'SUMMARY:Каждый день',
      'DTSTART:20260101T090000',
      'RRULE:FREQ=DAILY;UNTIL=20271231T235959',
    ])), { today: '2026-12-03' });

    expect(daily.occurrences[0].date).toBe('2026-11-02');
    expect(daily.occurrences.at(-1)?.date).toBe('2027-04-02');
    expect(daily.occurrences).toHaveLength(152);
    expect(daily.clipped).toEqual(['Каждый день']);

    const weekly = readIcs(wrap(event([
      'SUMMARY:По понедельникам',
      'DTSTART:20240101T090000',
      'RRULE:FREQ=WEEKLY;UNTIL=20271231T000000',
    ])), { today: '2026-12-03' });

    expect(weekly.occurrences.map((o) => o.date)).toContain('2026-12-07');
    expect(weekly.occurrences.at(-1)?.date).toBe('2027-03-29');
    expect(weekly.clipped).toEqual(['По понедельникам']);
  });

  it('counts COUNT from the first date, however long ago that was', () => {
    // Twenty Mondays from January: all over by June, nothing to lay out now.
    const read = readIcs(wrap(event([
      'SUMMARY:Курс',
      'DTSTART:20260105T090000',
      'RRULE:FREQ=WEEKLY;COUNT=20',
    ])), { today: '2026-12-03' });

    expect(read.occurrences).toEqual([]);
    // Over and done with: nothing to bring in later, only a past left out.
    expect(read.clipped).toEqual([]);
    expect(read.older).toBe(1);
  });

  it('leaves single entries from long ago out, as it does a series\' dates from then', () => {
    // A whole Google calendar exported carries years of one-off entries. Laid
    // out, they all came under «the days already gone», and one tick made
    // every one a worked shift with its money.
    const read = readIcs(wrap([
      event(['SUMMARY:Смена', 'DTSTART:20230310T090000', 'DTEND:20230310T170000']),
      event(['SUMMARY:Смена', 'DTSTART:20250610T090000', 'DTEND:20250610T170000']),
      event(['SUMMARY:Смена', 'DTSTART:20261120T090000', 'DTEND:20261120T170000']),
      event(['SUMMARY:Смена', 'DTSTART:20261210T090000', 'DTEND:20261210T170000']),
    ].join('\r\n')), { today: '2026-12-03' });

    // Last month's is still the person's to bring in; the older two are not.
    expect(read.occurrences.map((o) => o.date)).toEqual(['2026-11-20', '2026-12-10']);
    expect(read.older).toBe(2);
    expect(splitAtToday(read.occurrences, '2026-12-03').past.map((o) => o.date)).toEqual(['2026-11-20']);
  });

  it('leaves out a cancelled date and moves a moved one', () => {
    const read = readIcs(wrap([
      event([
        'UID:series-1',
        'SUMMARY:Смена',
        'DTSTART:20261201T100000',
        'DTEND:20261201T180000',
        'RRULE:FREQ=DAILY;COUNT=5',
        'EXDATE:20261202T100000',
      ]),
      event([
        'UID:series-1',
        'RECURRENCE-ID:20261203T100000',
        'SUMMARY:Смена',
        'DTSTART:20261206T100000',
        'DTEND:20261206T180000',
      ]),
    ].join('\r\n')), { today: '2026-12-01' });

    expect(read.occurrences.map((o) => o.date)).toEqual([
      '2026-12-01', '2026-12-04', '2026-12-05', '2026-12-06',
    ]);
  });

  it('reads a name with its escapes taken off', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Смена\\, бар\\; кухня\\nвечер \\\\ 2',
      'DTSTART:20261201T100000',
    ])), { today: '2026-12-01' });

    expect(read.occurrences[0].summary).toBe('Смена, бар; кухня вечер \\ 2');
  });

  it('refuses a weekly rule narrowed to some months rather than reading it as every week', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Летняя терраса',
      'DTSTART:20260601T100000',
      'RRULE:FREQ=WEEKLY;BYDAY=SA;BYMONTH=6,7,8',
    ])), { today: '2026-06-01' });

    expect(read.occurrences).toEqual([]);
    expect(read.unparsed).toEqual(['Летняя терраса']);
  });

  it('splits what is coming from what has passed', () => {
    const read = readIcs(wrap(event([
      'SUMMARY:Смена',
      'DTSTART:20261201T100000',
      'RRULE:FREQ=DAILY;COUNT=4',
    ])), { today: '2026-12-03' });

    const { coming, past } = splitAtToday(read.occurrences, '2026-12-03');

    expect(past.map((o) => o.date)).toEqual(['2026-12-01', '2026-12-02']);
    expect(coming.map((o) => o.date)).toEqual(['2026-12-03', '2026-12-04']);
  });
});

/*
 * Files as Google Calendar and Apple Calendar write them: a time zone block
 * with yearly rules of its own, alarms with summaries of their own, a series
 * with a date taken out, one moved and one called off, a folded line and the
 * escapes RFC 5545 puts in a name.
 */
describe('calendar files as the big two export them', () => {
  const fixture = (name: string) =>
    readFileSync(new URL(`../../shared/calendar/fixtures/${name}.ics`, import.meta.url), 'utf8');

  it('reads a Google export', () => {
    const read = readIcs(fixture('google'), { today: '2026-12-03' });
    const bar = read.occurrences.filter((o) => o.summary === 'Бар, вечер');
    const december = bar.map((o) => o.date).filter((date) => date.startsWith('2026-12'));

    // Mondays and Fridays; the 7th taken out, the 11th moved to the 12th,
    // the 18th called off.
    expect(december).toEqual([
      '2026-12-04', '2026-12-12', '2026-12-14', '2026-12-21', '2026-12-25', '2026-12-28',
    ]);
    expect(bar.every((o) => o.start === '18:00' && o.end === '02:00')).toBe(true);
    // The alarm's own summary is not the event's.
    expect(read.occurrences.some((o) => o.summary === 'Alarm notification')).toBe(false);
    expect(read.clipped).toEqual(['Бар, вечер']);
    expect(read.unparsed).toEqual([]);

    const dentist = read.occurrences.find((o) => o.summary === 'Стоматолог');

    expect(dentist?.date).toBe('2026-12-09');
  });

  it('reads an Apple export', () => {
    const read = readIcs(fixture('apple'), { today: '2026-12-03' });

    expect(read.occurrences).toEqual([
      { summary: 'Кухня', date: '2026-12-01', start: '15:00', end: '23:00' },
      { summary: 'Кухня', date: '2026-12-04', start: '15:00', end: '23:00' },
      { summary: 'Кухня', date: '2026-12-05', start: '15:00', end: '23:00' },
      { summary: 'Кухня', date: '2026-12-06', start: '15:00', end: '23:00' },
      {
        summary: 'Выходной у всей кухни; бар работает до последнего гостя, как обычно',
        date: '2026-12-24',
        start: null,
        end: null,
      },
    ]);
    expect(read.unparsed).toEqual([]);
    expect(read.clipped).toEqual([]);
  });
});
