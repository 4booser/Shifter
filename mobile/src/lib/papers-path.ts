import type { Lang } from '@/lib/i18n';

export interface PaperRange {
  from: string;
  to: string;
}

/*
 * The papers are asked for in the app's own language codes. The server reads
 * «uk» as Ukrainian and, for old clients, «ua» too; anything else is Russian,
 * so a code it does not know is a paper in the wrong language rather than an
 * error anybody would see.
 */

export const incomePdfPath = (lang: Lang, range: PaperRange): string =>
  `/shifter/v1/papers/income.pdf?from=${range.from}&to=${range.to}&lang=${lang}`;

export const accountantCsvPath = (lang: Lang, range: PaperRange): string =>
  `/shifter/v1/papers/accountant.csv?from=${range.from}&to=${range.to}&lang=${lang}`;
