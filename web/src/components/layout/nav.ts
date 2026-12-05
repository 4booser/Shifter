/**
 * Where the app goes, in one place.
 *
 * Nine destinations used to share the first level, on a phone's tab bar and
 * in the header alike, and neither had room for them: the tab bar ran off the
 * right edge of a 360px phone with the record page out of reach, and the
 * header was wider than the window up to about 1180px, which pushed search
 * and the account menu off screen. Four stay on the first level — the ones a
 * person opens every week — and everything else sits one tap away under
 * «More», grouped the way the design reference groups it. Changing which four
 * is a change to PRIMARY and nothing else: the tab bar, the header and the
 * «More» sheet all read from here.
 */

export interface NavItem {
  href: string;
  /** The English phrase, which is also the dictionary key. */
  label: string;
  icon: string;
}

export interface NavGroup {
  head: string;
  items: NavItem[];
}

export const PRIMARY: NavItem[] = [
  { href: '/dashboard', label: 'Calendar', icon: 'calendar' },
  { href: '/schedule', label: 'Schedule', icon: 'users' },
  { href: '/gigs', label: 'Gigs', icon: 'spark' },
  { href: '/payouts', label: 'Payouts', icon: 'wallet' },
];

/** The account's own pages: the last group under «More», and the account menu in the header as well. */
export const SERVICE: NavGroup = {
  head: 'Service',
  items: [
    { href: '/account', label: 'Account', icon: 'user' },
    { href: '/roster', label: 'Schedule for a team', icon: 'users' },
    { href: '/webhooks', label: 'Webhooks', icon: 'swap' },
    { href: '/whats-new', label: 'What’s new', icon: 'spark' },
  ],
};

export const MORE: NavGroup[] = [
  {
    head: 'Money',
    items: [
      { href: '/bank', label: 'Bank', icon: 'coins' },
      { href: '/stats', label: 'Statistics', icon: 'chart' },
      { href: '/report', label: 'Monthly report', icon: 'note' },
      { href: '/compare', label: 'Compare periods', icon: 'swap' },
    ],
  },
  {
    head: 'About you',
    items: [
      { href: '/wrapped', label: 'Your year', icon: 'trophy' },
      { href: '/cv', label: 'Your record', icon: 'user' },
      { href: '/assistant', label: 'Assistant', icon: 'note' },
      { href: '/contract', label: 'Questions to ask before you sign', icon: 'doc' },
    ],
  },
  SERVICE,
];

/** Every destination, first level and «More» alike: what the command palette offers. */
export const EVERYWHERE: NavItem[] = [...PRIMARY, ...MORE.flatMap((group) => group.items)];

/** Whether a link is the page being looked at: the page itself or anything under it, never a sibling that shares its first letters. */
export function isHere(pathname: string, href: string): boolean {
  return pathname === href || pathname.startsWith(`${href}/`);
}

/** Whether the page being looked at is one of those under «More», so the button that opens it can say so. */
export function inMore(pathname: string): boolean {
  return MORE.some((group) => group.items.some((item) => isHere(pathname, item.href)));
}
