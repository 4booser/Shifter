/**
 * Hours as every screen shows them: to a tenth, grouped and punctuated the
 * reader's way. «7,5», «2 512», and «114» for the 113.99999999999999 a month
 * of 9.5s and 7.5s adds up to.
 *
 * One rule because the statistics tile rounded to whole hours while the table
 * under it kept the tenth: a single 7.5-hour shift read «8» beside «₴750» and
 * «₴100 an hour», which a person checking a payslip cannot make add up.
 */
export function roundHours(value: number): number {
  return Math.round(value * 10) / 10;
}

export function formatHours(value: number, lang: string): string {
  return roundHours(value).toLocaleString(lang, { maximumFractionDigits: 1 });
}
