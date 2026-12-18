/**
 * Who wrote a line of a day's history, in the reader's words.
 *
 * The server names the writer with a short code of its own; a code with no
 * words here is shown as it came, which is better than a line with no writer.
 */
export function historySource(source: string, t: (key: string) => string): string {
  switch (source) {
    case 'app':
      return t('you');
    case 'webhook':
      return t('webhook');
    case 'assignment':
      return t('the rota board');
    case 'auto':
      return t('the schedule');
    // Written by an administrator from the person's own export, after their
    // records were lost: the one line that says the day was not typed in.
    case 'restore-records':
      return t('restored from file');
    default:
      return source;
  }
}
