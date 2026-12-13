'use client';

import type * as Wire from '@/lib/api/schema';

import { api } from './http';

export type GigCategory =
  | 'managing' | 'floor-manager' | 'chef' | 'sous-chef' | 'shift-lead'
  | 'bartender' | 'barback' | 'barista' | 'sommelier'
  | 'waiter' | 'runner' | 'host' | 'cashier' | 'busser'
  | 'cook-hot' | 'cook-cold' | 'cook-universal' | 'prep' | 'grill' | 'wok'
  | 'pizzaiolo' | 'sushi' | 'pastry' | 'baker'
  | 'dishwasher' | 'cleaner' | 'storekeeper' | 'courier' | 'catering'
  | 'administrator' | 'hookah' | 'shawarma' | 'butcher' | 'security' | 'dj' | 'promoter';

export type GigEmployment = 'freelance' | 'permanent';

/*
 * The shapes below are the server's, generated into shared/api/schema.ts.
 * What is written here is only what the board knows better than the wire
 * does: which words a category, a period, a status or a stage can be, and
 * fields an older server leaves out.
 */

/** Where a reply stands: quiet · direct · invited · open — see the server's GigResponse. */
export type ReplyStage = 'quiet' | 'direct' | 'invited' | 'open';

/**
 * GigDto. worked_here counts the times you have worked for this employer;
 * my_rating is what you last gave them, where you have rated them; trusted
 * says the venue's own history vouches for it, shifts that happened and people
 * who came back to say it went well; contact_seen_* is where the contacts on
 * this reply went, the count in separate occasions, not page loads; share_slug
 * is the unguessable half of the share link, given to the owner only; worth is
 * what this shift is worth against the hours the reader already works, a
 * positive difference better than their usual hour; urgent means somebody has
 * not turned up and the shift starts today.
 */
export interface Gig
  extends Omit<Wire.GigDto, 'category' | 'employment' | 'pay_period' | 'status' | 'my_response' | 'hidden'> {
  category: GigCategory;
  employment: GigEmployment;
  pay_period: 'hour' | 'shift' | 'month';
  status: 'open' | 'filled' | 'closed';
  /** The venue's own contacts arrive only once it has picked you. */
  my_response: (Omit<Wire.GigMyResponseDto, 'stage'> & { stage: ReplyStage }) | null;
  /** Taken off the board by the team or by complaints. Only ever true on the owner's own copy; an older server sends nothing. */
  hidden?: boolean;
}

/** GigSaveDto, every field as the listing carries it; urgent (somebody has not turned up and the shift starts today) may be left out. */
export interface GigSave
  extends Pick<Gig, Exclude<keyof Wire.GigSaveDto, 'urgent'>>,
    Partial<Pick<Wire.GigSaveDto, 'urgent'>> {}

/** GigResponseDto. Phone and telegram are null until the person opened them; a quiet reply has none to show. */
export interface GigReply extends Omit<Wire.GigResponseDto, 'stage'> {
  stage: ReplyStage;
}

/** One of the reader's own listings with the replies to it. */
export interface GigWithReplies extends Omit<Wire.GigWithResponsesDto, 'gig' | 'replies'> {
  gig: Gig;
  replies: GigReply[];
}

const GIGS = '/shifter/v1/gigs';

/** How many listings one page of the board brings. A page that comes back full means there may be more. */
export const BOARD_PAGE = 50;

/** The page that came after, added to what is already shown. A listing on both, because the board moved between the
 * two reads, is shown once, as the newer page has it. */
export const withPage = (shown: readonly Gig[], page: readonly Gig[]): Gig[] => {
  const fresh = new Set(page.map((gig) => gig.id));

  return [...shown.filter((gig) => !fresh.has(gig.id)), ...page];
};

/** The most of the board a single view reads in one go: the calendar's month or year, which sums every day. */
export const BOARD_WHOLE = 1000;

/** The board from its start, a page at a time, until `want` listings are in hand or it runs out. `more` says a full
 * page ended it, so there may be further pages. */
export const boardUpTo = async (
  read: (offset: number) => Promise<Gig[]>,
  want: number,
): Promise<{ gigs: Gig[]; more: boolean }> => {
  let gigs: Gig[] = [];
  let offset = 0;

  for (;;) {
    const page = await read(offset);

    gigs = withPage(gigs, page);
    offset += page.length;

    if (page.length < BOARD_PAGE) return { gigs, more: false };
    if (offset >= want) return { gigs, more: true };
  }
};

export const gigApi = {
  /** One page of the board, nearest first, from the listing at `offset`. */
  board: (from: string, to: string, category: string | null, city: string, employment: GigEmployment, offset = 0) => {
    const filters =
      (category !== null ? `&category=${category}` : '')
      + (city.trim() !== '' ? `&city=${encodeURIComponent(city.trim())}` : '')
      + `&employment=${employment}`;

    return api<Gig[]>(`${GIGS}?from=${from}&to=${to}${filters}&offset=${offset}&limit=${BOARD_PAGE}`);
  },
  create: (body: GigSave) => api<Gig>(GIGS, { body }),
  update: (id: number, body: GigSave) => api<Gig>(`${GIGS}/${id}`, { method: 'PUT', body }),
  setStatus: (id: number, status: 'open' | 'filled' | 'closed') =>
    api<Gig>(`${GIGS}/${id}/status`, { method: 'PUT', body: { status } }),
  mine: () => api<GigWithReplies[]>(`${GIGS}/mine`),
  myReplies: () => api<Gig[]>(`${GIGS}/replies`),
  respond: (id: number, body: Omit<Wire.GigRespondDto, 'quiet'> & Partial<Pick<Wire.GigRespondDto, 'quiet'>>) =>
    api<Gig>(`${GIGS}/${id}/respond`, { body }),
  /** The person's own yes on a quiet reply: their contacts go over now. */
  open: (id: number, body: Pick<Wire.GigRespondDto, 'phone' | 'telegram'>) =>
    api<Gig>(`${GIGS}/${id}/respond/open`, { body: { message: null, ...body } }),
  withdraw: (id: number) => api<void>(`${GIGS}/${id}/respond`, { method: 'DELETE' }),
  /** What the venue leaves behind when it picks somebody. Both may be null. */
  accept: (id: number, replyId: number, body: Wire.GigAcceptDto) =>
    api<GigReply>(`${GIGS}/${id}/replies/${replyId}/accept`, { body }),
};

/** The whole trade, grouped the way a venue's org chart reads. */
export const GIG_CATEGORIES: { id: GigCategory; emoji: string; label: string; group: string }[] = [
  { id: 'managing', emoji: '🎩', label: 'General manager', group: 'Management' },
  { id: 'floor-manager', emoji: '📋', label: 'Floor manager', group: 'Management' },
  { id: 'administrator', emoji: '🛎️', label: 'Administrator', group: 'Management' },
  { id: 'chef', emoji: '👨‍🍳', label: 'Head chef', group: 'Management' },
  { id: 'sous-chef', emoji: '🥇', label: 'Sous chef', group: 'Management' },
  { id: 'shift-lead', emoji: '⭐', label: 'Shift lead', group: 'Management' },
  { id: 'bartender', emoji: '🍸', label: 'Bartender', group: 'Bar' },
  { id: 'barback', emoji: '🧊', label: 'Barback', group: 'Bar' },
  { id: 'barista', emoji: '☕', label: 'Barista', group: 'Bar' },
  { id: 'sommelier', emoji: '🍷', label: 'Sommelier', group: 'Bar' },
  { id: 'hookah', emoji: '💨', label: 'Hookah master', group: 'Bar' },
  { id: 'waiter', emoji: '🍽️', label: 'Waiter', group: 'Floor' },
  { id: 'runner', emoji: '🏃', label: 'Runner', group: 'Floor' },
  { id: 'host', emoji: '💁', label: 'Host', group: 'Floor' },
  { id: 'cashier', emoji: '💳', label: 'Cashier', group: 'Floor' },
  { id: 'busser', emoji: '🧹', label: 'Busser', group: 'Floor' },
  { id: 'cook-hot', emoji: '🔥', label: 'Hot line cook', group: 'Kitchen' },
  { id: 'cook-cold', emoji: '🥗', label: 'Cold side cook', group: 'Kitchen' },
  { id: 'cook-universal', emoji: '🍳', label: 'Line cook, all stations', group: 'Kitchen' },
  { id: 'prep', emoji: '🔪', label: 'Prep cook', group: 'Kitchen' },
  { id: 'grill', emoji: '🍖', label: 'Grill cook', group: 'Kitchen' },
  { id: 'wok', emoji: '🥡', label: 'Wok cook', group: 'Kitchen' },
  { id: 'pizzaiolo', emoji: '🍕', label: 'Pizzaiolo', group: 'Kitchen' },
  { id: 'sushi', emoji: '🍣', label: 'Sushi chef', group: 'Kitchen' },
  { id: 'shawarma', emoji: '🌯', label: 'Shawarma cook', group: 'Kitchen' },
  { id: 'butcher', emoji: '🥩', label: 'Butcher', group: 'Kitchen' },
  { id: 'pastry', emoji: '🍰', label: 'Pastry chef', group: 'Bakery' },
  { id: 'baker', emoji: '🥐', label: 'Baker', group: 'Bakery' },
  { id: 'dishwasher', emoji: '🫧', label: 'Dishwasher', group: 'Back of house' },
  { id: 'cleaner', emoji: '🧼', label: 'Cleaner', group: 'Back of house' },
  { id: 'storekeeper', emoji: '📦', label: 'Storekeeper', group: 'Back of house' },
  { id: 'security', emoji: '🛡️', label: 'Security', group: 'Back of house' },
  { id: 'courier', emoji: '🛵', label: 'Courier', group: 'Delivery' },
  { id: 'catering', emoji: '🥂', label: 'Catering crew', group: 'Events' },
  { id: 'dj', emoji: '🎧', label: 'DJ', group: 'Events' },
  { id: 'promoter', emoji: '📣', label: 'Promoter', group: 'Events' },
];

export const GIG_GROUPS = ['Management', 'Bar', 'Floor', 'Kitchen', 'Bakery', 'Back of house', 'Delivery', 'Events'];

/** Client-side shrink: centre-fit to 900px, JPEG, stepped down under the wire budget. */
export function shrinkPhoto(file: File): Promise<string> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();

    reader.onerror = () => reject(new Error('read'));
    reader.onload = () => {
      const image = new Image();

      image.onerror = () => reject(new Error('decode'));
      image.onload = () => {
        // A photo has to have a photo in it.
        if (Math.min(image.width, image.height) < 64) {
          reject(new Error('tiny'));

          return;
        }

        const scale = Math.min(1, 900 / Math.max(image.width, image.height));
        const canvas = document.createElement('canvas');

        canvas.width = Math.round(image.width * scale);
        canvas.height = Math.round(image.height * scale);
        const ctx = canvas.getContext('2d');

        if (ctx === null) {
          reject(new Error('canvas'));

          return;
        }

        ctx.drawImage(image, 0, 0, canvas.width, canvas.height);

        let quality = 0.8;
        let url = canvas.toDataURL('image/jpeg', quality);

        while (url.length > 200_000 && quality > 0.35) {
          quality -= 0.1;
          url = canvas.toDataURL('image/jpeg', quality);
        }

        resolve(url);
      };
      image.src = String(reader.result);
    };
    reader.readAsDataURL(file);
  });
}

export const categoryOf = (id: string) =>
  GIG_CATEGORIES.find((entry) => entry.id === id) ?? GIG_CATEGORIES[0];

// ==== The seekers' side ====

/** SeekerDto. Phone and telegram come on the reader's own card only; anybody else's are asked for, one card at a time. Hidden is off the board by the team's hand, only ever true on the reader's own card. */
export interface Seeker extends Omit<Wire.SeekerDto, 'categories' | 'employment' | 'pay_period'> {
  categories: GigCategory[];
  employment: 'freelance' | 'permanent' | 'any';
  pay_period: 'hour' | 'shift' | 'month' | null;
}

/** How to reach the person on a card. */
export type SeekerContact = Wire.SeekerContactDto;

/** The contacts a card arrived with, if it arrived with any. */
export const contactOn = (seeker: Pick<Seeker, 'phone' | 'telegram'>): SeekerContact | null =>
  seeker.phone !== null || seeker.telegram !== null
    ? { phone: seeker.phone, telegram: seeker.telegram }
    : null;

/** SeekerSaveDto, with what the form always fills. */
export interface SeekerSave extends Omit<Wire.SeekerSaveDto, 'categories' | 'employment' | 'city'> {
  categories: string[];
  employment: 'freelance' | 'permanent' | 'any';
  city: string;
}

export const seekerApi = {
  list: (category: string | null, city: string, employment: string) =>
    api<Seeker[]>(
      `${GIGS}/seekers?employment=${employment}`
      + (category !== null ? `&category=${category}` : '')
      + (city.trim() !== '' ? `&city=${encodeURIComponent(city.trim())}` : ''),
    ),
  mine: () => api<Seeker | Wire.NoSeekerDto>(`${GIGS}/seeker`),
  save: (body: SeekerSave) => api<Seeker>(`${GIGS}/seeker`, { method: 'PUT', body }),
  /** Asked for by a person pressing a button: each one is counted and written down on the other side. */
  // Asked of the server each time and kept nowhere: the offline copy of the
  // app's data is no place for somebody else's phone number, and each showing
  // is something the server keeps a note of.
  contact: (id: number) => api<SeekerContact>(`${GIGS}/seekers/${id}/contact`, { fresh: true }),
};

// ==== Reviews ====

export type PendingReview = Wire.PendingReviewDto;

export const WORKER_CHIPS = ['punctual', 'fast', 'self-starter', 'would-rehire'] as const;
export const EMPLOYER_CHIPS = ['pays-on-time', 'as-promised', 'good-crew', 'would-return'] as const;

export const reviewApi = {
  pending: () => api<PendingReview[]>(`${GIGS}/reviews/pending`),
  send: (listingId: number, body: Wire.ReviewSaveDto) => api<Wire.ReviewDto>(`${GIGS}/${listingId}/reviews`, { body }),
};

// ==== Calling back somebody who already worked out ====

export type KnownWorker = Wire.KnownWorkerDto;

/** What the board pays for a job in a city; mine is the reader's own average hourly rate, where they are paid by the hour. */
export interface MarketBand extends Omit<Wire.MarketReadingDto, 'standing'> {
  /** Null with nothing to compare. */
  standing: 'below' | 'usual' | 'above' | null;
}

export const marketApi = {
  band: (city: string, category: string) =>
    api<MarketBand>(
      `${GIGS}/market?city=${encodeURIComponent(city.trim())}&category=${category}`,
    ),
};

export const inviteApi = {
  known: () => api<KnownWorker[]>(`${GIGS}/known-workers`),
  invite: (listingId: number, userId: number) =>
    api<void>(`${GIGS}/${listingId}/invite/${userId}`, { method: 'POST', body: {} }),
};

// ==== Complaints and blocks ====

export type ReportReason = 'fraud' | 'abuse' | 'not-a-job' | 'other';

/** The short list a complaint is chosen from, in the order a person reaches for them. */
export const REPORT_REASONS: { id: ReportReason; label: string }[] = [
  { id: 'fraud', label: 'A scam: money up front, a card number' },
  { id: 'abuse', label: 'Rude or offensive' },
  { id: 'not-a-job', label: 'Not a job in our trade' },
  { id: 'other', label: 'Something else' },
];

/** What a complaint or a block is about: a listing or a card by its id, or a listing by the slug of its public page. */
export type ReportTarget = { kind: 'gig' | 'seeker'; id: number } | { kind: 'gig'; slug: string };

/** Somebody the reader chose not to see, by the name they saw them under. */
export type BlockedPerson = Wire.GigBlockDto;

/** GigReportSaveDto without its target, which ReportTarget names. */
export interface ReportSave extends Pick<Wire.GigReportSaveDto, 'text' | 'block'> {
  reason: ReportReason;
}

export const moderationApi = {
  report: (target: ReportTarget, body: ReportSave) =>
    api<Wire.GigReportAnswerDto>(`${GIGS}/reports`, { body: { ...target, ...body } }),
  block: (target: ReportTarget) => api<void>(`${GIGS}/blocks`, { body: target }),
  blocks: () => api<BlockedPerson[]>(`${GIGS}/blocks`),
  unblock: (id: number) => api<void>(`${GIGS}/blocks/${id}`, { method: 'DELETE' }),
};
