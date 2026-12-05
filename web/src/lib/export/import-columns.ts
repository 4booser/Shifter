/**
 * The columns the server's spreadsheet import reads, in the order the import
 * window offers them, each with the label it is shown under. Kept beside the
 * shared list in shared/import/import.cases.json, which the server's reader is
 * held to as well, so the window never offers a column nothing reads.
 */
export const IMPORT_COLUMNS = [
  { id: 'date', label: 'Date' },
  { id: 'hours', label: 'Hours' },
  { id: 'earned', label: 'Earned' },
  { id: 'tips', label: 'Tips' },
  // A sheet of shifts names each by its template, and that column is read
  // as the place: the template is what the import finds or makes from it.
  { id: 'place', label: 'Place or shift' },
  { id: 'currency', label: 'Currency' },
  { id: 'note', label: 'Note' },
] as const;
