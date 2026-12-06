import { File, Paths } from 'expo-file-system';
import { isAvailableAsync, shareAsync } from 'expo-sharing';

import { ADDRESS_FAULT, API_BASE, clientHeaders, getSession } from '@/lib/api';
import { t, useLang } from '@/lib/i18n';
import { accountantCsvPath, incomePdfPath, PaperRange } from '@/lib/papers-path';

export type { PaperRange } from '@/lib/papers-path';

/** How long a file of papers may take to arrive. */
const PAPERS_WAIT_MS = 120_000;

/** The papers, handed over as files. */
async function pull(path: string, name: string, mime: string, uti: string, title: string):
  Promise<'shared' | 'unavailable' | 'failed'> {
  if (!(await isAvailableAsync())) return 'unavailable';

  if (ADDRESS_FAULT !== null) return 'failed';

  const token = getSession()?.access_token ?? '';
  // A whole year of papers takes a while on a weak network, but not for ever:
  // the phone's own fetch would otherwise wait on a dead connection.
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), PAPERS_WAIT_MS);
  let bytes: Uint8Array;

  try {
    const response = await fetch(`${API_BASE}${path}`, {
      headers: { Authorization: `Bearer ${token}`, ...clientHeaders() },
      signal: controller.signal,
    });

    if (!response.ok) return 'failed';

    bytes = new Uint8Array(await response.arrayBuffer());
  } catch {
    return 'failed';
  } finally {
    clearTimeout(timer);
  }

  const file = new File(Paths.cache, name);

  file.create({ overwrite: true });
  file.write(bytes);

  await shareAsync(file.uri, { mimeType: mime, UTI: uti, dialogTitle: title });

  return 'shared';
}

/** The stretches people are actually asked for. */
export function paperRanges(): { label: string; range: PaperRange }[] {
  const today = new Date();
  const iso = (date: Date) => date.toISOString().slice(0, 10);
  const to = iso(today);
  const year = to.slice(0, 4);

  const firstOfMonth = new Date(Date.UTC(today.getUTCFullYear(), today.getUTCMonth(), 1));
  const lastMonthEnd = new Date(firstOfMonth.getTime() - 86400000);
  const lastMonthStart = new Date(Date.UTC(lastMonthEnd.getUTCFullYear(), lastMonthEnd.getUTCMonth(), 1));

  const quarter = Math.floor(today.getUTCMonth() / 3);
  const prevQuarterStart = new Date(Date.UTC(today.getUTCFullYear(), quarter * 3 - 3, 1));
  const prevQuarterEnd = new Date(Date.UTC(today.getUTCFullYear(), quarter * 3, 0));

  const threeBack = new Date(today.getTime() - 91 * 86400000);

  return [
    { label: 'С начала года', range: { from: `${year}-01-01`, to } },
    { label: 'Последние 3 месяца', range: { from: iso(threeBack), to } },
    { label: 'Прошлый месяц', range: { from: iso(lastMonthStart), to: iso(lastMonthEnd) } },
    { label: 'Прошлый квартал', range: { from: iso(prevQuarterStart), to: iso(prevQuarterEnd) } },
  ];
}

/*
 * Both papers come in the language the app is in at the moment of asking,
 * read here rather than passed in: a caller that had to remember it is how
 * the statement from the report screen came out Russian whatever was chosen.
 */

export function shareIncomePdf(range: PaperRange) {
  return pull(
    incomePdfPath(useLang.getState().lang, range),
    `income-${range.from}-${range.to}.pdf`,
    'application/pdf',
    'com.adobe.pdf',
    t('Справка о доходе'),
  );
}

export function shareAccountantCsv(range: PaperRange) {
  return pull(
    accountantCsvPath(useLang.getState().lang, range),
    `income-${range.from}-${range.to}.csv`,
    'text/csv',
    'public.comma-separated-values-text',
    t('CSV бухгалтеру'),
  );
}

export function shareTakeout() {
  return pull(
    '/shifter/v1/account/export',
    `shifter-export-${new Date().toISOString().slice(0, 10)}.zip`,
    'application/zip',
    'public.zip-archive',
    t('Весь аккаунт'),
  );
}
