/** One entry of «What’s new»: a date, a headline and what changed, each an English phrase that is also the dictionary key. */
export interface Release {
  date: string;
  icon: string;
  title: string;
  points: string[];
}

/**
 * Newest first; hand-written because a changelog is an editorial act. A change
 * people will notice adds its entry here in the same pull request.
 */
export const RELEASES: Release[] = [
  {
    date: '2026-12-05',
    icon: '🧭',
    title: 'The web on a phone',
    points: [
      'Four sections at the bottom and everything else under «More»',
      'The calendar is on the first screen, and no page is wider than the phone',
      'Every page has a title of its own in the tab',
    ],
  },
  {
    date: '2026-12-05',
    icon: '🛡️',
    title: 'A calmer gig board',
    points: [
      'A listing can be reported and a person blocked; the team takes listings down without anybody touching the database',
      'No more than two urgent alerts an evening for each person',
      'A public page of a listing waits a week after the account was made',
    ],
  },
  {
    date: '2026-12-05',
    icon: '📥',
    title: 'Imports that only add',
    points: [
      'XLSX and CSV, cp1251 included, are read on the server, with dates in the column’s own order',
      'A calendar file or a photo of the rota adds shifts and never wipes a day',
    ],
  },
  {
    date: '2026-12-04',
    icon: '👥',
    title: 'Teams, run properly',
    points: [
      'Remove a member, rename the team, hand it over or tie it to one of your places',
      'An invite code lasts a week, and joining can wait for the manager’s approval',
      'Your gigs are shown to the team only if you agree to it separately',
    ],
  },
  {
    date: '2026-11-13',
    icon: '🧩',
    title: 'Schedule by link: positions and «Fill the month»',
    points: [
      'Opening hours of the venue and positions with hours of their own',
      'Usual days by weekday or as a cycle, like 2/2',
      '«Fill the month» puts everybody on their usual days in one press',
      'A day can be just «on», with no set time',
    ],
  },
  {
    date: '2026-11-11',
    icon: '🗓️',
    title: 'Schedule by link',
    points: [
      'A month for the whole crew as people × days, written by one person',
      'Nobody needs an account: one link in the work chat opens it',
      'Nothing from it reaches anybody’s own calendar, money or team',
    ],
  },
  {
    date: '2026-11-09',
    icon: '⏰',
    title: 'Shift hours by weekday',
    points: [
      'A shift template can keep other hours on some weekdays',
      'The shift opens and closes itself on schedule',
      'Changes to a day save at once',
    ],
  },
  {
    date: '2026-09-17',
    icon: '🔑',
    title: 'Sign in with Google on the phone',
    points: ['The same Google account opens the app and the web'],
  },
  {
    date: '2026-09-13',
    icon: '👀',
    title: 'See it on an example',
    points: ['Half a year of somebody’s invented work opens with one press, with no sign-up'],
  },
  {
    date: '2026-09-03',
    icon: '🔎',
    title: 'The pass over everything',
    points: [
      'Every hint, link and state colour is readable now — measured against the ground it sits on, not guessed at',
      'The report and the payslip print on paper rather than on your theme: a dark screen used to hand you a blank page',
      'A day cannot be lost in silence any more: where the browser refuses to hold it, the app says so instead of looking saved',
      'Words bend after numbers everywhere — «1 день», «2 смены», «2 304 часа» — including in the letters and notifications the server writes',
      'A shift can no longer be discarded by one stray press, and the panel says what the next press will do',
      'Every field, button and day of the year can be reached and heard without a mouse',
      'A deploy landing under an open tab reloads it instead of leaving it half-broken',
    ],
  },
  {
    date: '2026-08-30',
    icon: '🌙',
    title: 'The night of locks',
    points: [
      'Five wrong passwords shut the door for a quarter hour — on every door, not just the front one',
      'Two-factor sign-in, password change and «forgot password» now work from the phone',
      'Sign-in errors speak your language and say how long the lock lasts',
      'The reset form sends one letter per ten minutes — nobody can point it at your inbox',
    ],
  },
  {
    date: '2026-08-30',
    icon: '📱',
    title: 'The phone catches up',
    points: [
      'Hide amounts on the phone too: ₴••• everywhere, even in the wage push',
      'Sales get steppers in the day editor; the brief draws its month right under itself',
      'A forgotten running shift knocks on its own and closes at the plan, not at the timer',
      'Close a pay period — paid in full or written off — right from the payouts card',
    ],
  },
  {
    date: '2026-08-30',
    icon: '🟪',
    title: 'A year at a glance',
    points: [
      'A year of weeks as a heat strip on both platforms — an empty cell is not a zero',
      'One payday everywhere: the chart, the brief and the assistant finally agree',
      'Ask «когда придут деньги» — the assistant names the day and the figure',
      'The rain card and the calendar-subscription switch reached the pocket',
    ],
  },
  {
    date: '2026-08-26',
    icon: '🔐',
    title: 'Security and the bot',
    points: [
      'Two-factor sign-in with QR setup and backup codes',
      'A Telegram bot: «сегодня», «завтра», clock in and out from the chat',
      'Every day keeps a history of who wrote to it',
      'Download your whole account as one archive',
    ],
  },
  {
    date: '2026-08-26',
    icon: '📋',
    title: 'The manager’s board',
    points: [
      'Plan people × days, publish a week with one push per person',
      'Accepting places the shift with the person’s own rate',
      'Declines come back red with a replan badge',
      'Invite by link: shifter.ink/join?code=…',
    ],
  },
  {
    date: '2026-08-26',
    icon: '🎨',
    title: 'Statistics redrawn',
    points: [
      'Months as bars that read well with one month of data',
      'The money as one assembly bar with its cuts hanging under it',
      'The week as seven bands on a 24-hour track',
      'The clock as a ring; the hourly rate as a zoomed line with a verdict',
    ],
  },
  {
    date: '2026-08-25',
    icon: '📸',
    title: 'The rota, photographed',
    points: [
      'A photo of the wall schedule becomes days on the calendar',
      'Preview with conflicts flagged; one Cmd+Z takes it all back',
      'Real clock-in and clock-out times now price the shift',
      'Pauses bank unpaid minutes into the day’s break',
    ],
  },
  {
    date: '2026-08-25',
    icon: '⚡',
    title: 'The living calendar',
    points: [
      'Twenty steps of undo behind Cmd+Z, with redo',
      'Drag a shift between days; Alt copies it',
      'Cmd-click gathers days for bulk actions',
      'A flick turns the month on the phone',
    ],
  },
  {
    date: '2026-08-25',
    icon: '🔔',
    title: 'Push, properly',
    points: [
      'Tomorrow’s shift the evening before; unclosed days nudged',
      'Payday mornings and a Sunday digest',
      'A calendar-subscription feed for Google and Apple Calendar',
      'The monthly report: waterfall, ledger, print and XLSX',
    ],
  },
];
