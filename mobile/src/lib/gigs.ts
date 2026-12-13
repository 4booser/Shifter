import type * as Wire from '@/lib/api-schema';
import { spaced } from '@/lib/format';
import { t } from '@/lib/i18n';

/** Where a listing being written waits between visits to the form. It is the person's, and goes when they sign out. */
export const GIG_DRAFT_KEY = 'shifter.gig-draft';

/** The trade, named the way people in it speak. */
export const TRADES: Record<string, { emoji: string; label: string }> = {
  managing: { emoji: '🎩', label: 'управляющий' },
  'floor-manager': { emoji: '📋', label: 'менеджер зала' },
  administrator: { emoji: '🛎️', label: 'администратор' },
  chef: { emoji: '👨‍🍳', label: 'шеф-повар' },
  'sous-chef': { emoji: '🥇', label: 'су-шеф' },
  'shift-lead': { emoji: '⭐', label: 'старший смены' },
  bartender: { emoji: '🍸', label: 'бармен' },
  barback: { emoji: '🧊', label: 'барбек' },
  barista: { emoji: '☕', label: 'бариста' },
  sommelier: { emoji: '🍷', label: 'сомелье' },
  hookah: { emoji: '💨', label: 'кальянщик' },
  waiter: { emoji: '🍽️', label: 'официант' },
  runner: { emoji: '🏃', label: 'раннер' },
  host: { emoji: '💁', label: 'хостес' },
  cashier: { emoji: '💳', label: 'кассир' },
  busser: { emoji: '🧹', label: 'сборщик столов' },
  'cook-hot': { emoji: '🔥', label: 'повар горячего цеха' },
  'cook-cold': { emoji: '🥗', label: 'повар холодного цеха' },
  'cook-universal': { emoji: '🍳', label: 'повар-универсал' },
  prep: { emoji: '🔪', label: 'заготовщик' },
  grill: { emoji: '🍖', label: 'гриль' },
  wok: { emoji: '🥡', label: 'вок-повар' },
  pizzaiolo: { emoji: '🍕', label: 'пиццайоло' },
  sushi: { emoji: '🍣', label: 'сушист' },
  shawarma: { emoji: '🌯', label: 'шаурмист' },
  butcher: { emoji: '🥩', label: 'мясник-обвальщик' },
  pastry: { emoji: '🍰', label: 'кондитер' },
  baker: { emoji: '🥐', label: 'пекарь' },
  dishwasher: { emoji: '🫧', label: 'посудомойщик' },
  cleaner: { emoji: '🧼', label: 'уборщик' },
  storekeeper: { emoji: '📦', label: 'кладовщик' },
  security: { emoji: '🛡️', label: 'охранник' },
  courier: { emoji: '🛵', label: 'курьер' },
  catering: { emoji: '🥂', label: 'кейтеринг' },
  dj: { emoji: '🎧', label: 'диджей' },
  promoter: { emoji: '📣', label: 'промоутер' },
};

export const tradeOf = (id: string) => TRADES[id] ?? { emoji: '💼', label: id };

/** GigMyResponseDto: your own reply to a listing. The venue's own contacts are there only once it has picked you. */
export interface GigMyResponse extends Omit<Wire.GigMyResponseDto, 'stage'> {
  /** Where the answer has got to. */
  stage: 'quiet' | 'direct' | 'invited' | 'open';
}

/**
 * GigDto, as far as the phone reads it. urgent: somebody has not turned up and
 * the shift starts today. worth: what this shift is worth against the hours
 * the reader already works; its difference_percent is positive where it is
 * better than their usual hour.
 */
export interface Gig
  extends Pick<
    Wire.GigDto,
    | 'id'
    | 'venue'
    | 'category'
    | 'photos'
    | 'schedule'
    | 'title'
    | 'details'
    | 'date'
    | 'start'
    | 'end'
    | 'pay_amount'
    | 'pay_percent'
    | 'city'
    | 'slots'
    | 'status'
    | 'created_at'
    | 'employer_rating'
    | 'employer_count'
    | 'responses'
    | 'is_mine'
    | 'urgent'
    | 'worth'
  > {
  employment: 'freelance' | 'permanent';
  pay_period: 'hour' | 'shift' | 'month';
  my_response: GigMyResponse | null;
  /** Taken off the board by the team or by complaints. Only ever true on the owner's own copy; an older server sends nothing. */
  hidden?: Wire.GigDto['hidden'];
}

/** GigResponseDto, as the employer's half of the board reads it: a reply to one of your own listings. */
export interface GigReply
  extends Pick<
    Wire.GigResponseDto,
    | 'id'
    | 'user_id'
    | 'name'
    | 'message'
    | 'phone'
    | 'telegram'
    | 'accepted'
    | 'worker_rating'
    | 'worker_count'
    | 'created_at'
  > {
  stage: GigMyResponse['stage'];
}

/** GigWithResponsesDto: one of your own listings, with the replies to it. */
export interface MyListing extends Omit<Wire.GigWithResponsesDto, 'gig' | 'replies'> {
  gig: Gig;
  replies: GigReply[];
}

/** "₴250 за час + 3% с продаж" — base, percent, or the two stacked. */
export function payLine(gig: Gig): string {
  const period =
    gig.pay_period === 'hour' ? t('за час') : gig.pay_period === 'month' ? t('в месяц') : t('за смену');
  const base = gig.pay_amount > 0 ? `₴${spaced(gig.pay_amount)} ${period}` : null;
  const percent = gig.pay_percent !== null ? `${gig.pay_percent}% ${t('с продаж')}` : null;

  return [base, percent].filter((part) => part !== null).join(' + ');
}

/** How long a vacancy has been sitting there. */
export function postedAgo(iso: string): string {
  const days = Math.floor((Date.now() - new Date(iso).getTime()) / 86_400_000);

  if (days <= 0) return t('сегодня');
  if (days === 1) return t('вчера');
  if (days < 7) return `${days} ${t('дн. назад')}`;
  if (days < 31) {
    const weeks = Math.floor(days / 7);

    return weeks === 1 ? t('неделю назад') : `${weeks} ${t('нед. назад')}`;
  }

  const months = Math.floor(days / 30);

  return months === 1 ? t('месяц назад') : `${months} ${t('мес. назад')}`;
}

/** How many listings one page of the board brings. A page that comes back full means there may be more. */
export const BOARD_PAGE = 50;

/** One page of the board, nearest first, from the listing at `offset`, of one trade when one is picked: the server
 * narrows it, since the pages not yet read may hold that trade too. */
export const boardPath = (
  from: string,
  to: string,
  employment: 'freelance' | 'permanent',
  offset = 0,
  category: string | null = null,
): string =>
  `/shifter/v1/gigs?from=${from}&to=${to}&employment=${employment}` +
  (category === null ? '' : `&category=${encodeURIComponent(category)}`) +
  `&offset=${offset}&limit=${BOARD_PAGE}`;

/** The page that came after, added to what is already shown. A listing on both, because the board moved between the
 * two reads, is shown once, as the newer page has it. */
export const withPage = (shown: readonly Gig[], page: readonly Gig[]): Gig[] => {
  const fresh = new Set(page.map((gig) => gig.id));

  return [...shown.filter((gig) => !fresh.has(gig.id)), ...page];
};

/** Only the photos that are actually there. */
export const photosOf = (gig: Gig): string[] => gig.photos.filter((url) => url.trim() !== '');

/** The vacancy's own terms, in the shape a shift template takes. */
export const templateFromGig = (gig: Gig) => ({
  name: gig.title.slice(0, 40),
  symbol: null,
  location_id: null,
  start_time: gig.start,
  end_time: gig.end,
  salary_period: gig.pay_period === 'shift' ? 'day' : gig.pay_period,
  salary_amount: gig.pay_amount,
  break_minutes: 0,
  colour: null,
  revenue_percent: gig.pay_percent,
  tip_source: 'personal',
  tip_pool_percent: null,
});

// ==== Complaints and blocks ====

export type ReportReason = 'fraud' | 'abuse' | 'not-a-job' | 'other';

/** The short list a complaint is chosen from, in the order a person reaches for them. */
export const REPORT_REASONS: { id: ReportReason; label: string }[] = [
  { id: 'fraud', label: 'Мошенничество: деньги вперёд, номер карты' },
  { id: 'abuse', label: 'Грубо или оскорбительно' },
  { id: 'not-a-job', label: 'Это не работа в нашей сфере' },
  { id: 'other', label: 'Другое' },
];

/**
 * The one request a complaint about a listing makes. With a reason it is a
 * complaint, which can hide the poster as well; without one it is only the
 * hiding, which needs no reason given to anybody.
 */
export const reportRequest = (
  gigId: number,
  reason: ReportReason | null,
  text: string,
  block: boolean,
): { path: string; body: Record<string, unknown> } | null => {
  if (reason !== null) {
    return {
      path: '/shifter/v1/gigs/reports',
      body: { kind: 'gig', id: gigId, reason, text: text.trim() === '' ? null : text.trim(), block },
    };
  }

  return block ? { path: '/shifter/v1/gigs/blocks', body: { kind: 'gig', id: gigId } } : null;
};

/** A repeated complaint answers 409 with gig.reported, but the hiding asked for with it still happened on the server. */
export function hiddenAnyway(code: string | null | undefined, block: boolean): boolean {
  return block && code === 'gig.reported';
}
