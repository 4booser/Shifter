/*
 * Ukrainian for the Russian that shared/ itself writes, read by the web and
 * by the phone.
 *
 * The shared arithmetic keeps a few words as data rather than as phrases: a
 * bank category is a value there, the name of a gathered band is a default,
 * an insight carries its reason. Each client used to translate them in its
 * own dictionary, so every one was translated twice and the two could part.
 * They are translated here once; the web spreads this table into both of its
 * dictionaries (Russian being the key itself) and the phone into its only one.
 *
 * Keyed by the Russian exactly as shared/ writes it. A Russian word added
 * there belongs here, unless it is never shown: web/tests/uk-agreement.spec.ts
 * reads shared/ and fails on one that is in neither this table nor its list
 * of words that are not phrases.
 */
export const UK_COMMON: Record<string, string> = {
  // The bank's categories, mono.ts and spend-viz.ts.
  'Продукты': 'Продукти',
  'Кафе и бары': 'Кафе і бари',
  'Транспорт': 'Транспорт',
  'Одежда': 'Одяг',
  'Здоровье': "Здоров'я",
  'Дом': 'Дім',
  'Связь и подписки': "Зв'язок і підписки",
  'Развлечения': 'Розваги',
  'Переводы': 'Перекази',
  'Другое': 'Інше',
  // What a chart gathers the small ones under, spend-viz.ts and mono-flow.ts.
  'остальное': 'решта',
  // The bands the money flow invents to make both sides meet, mono-flow.ts.
  'из остатка': 'із залишку',
  'осталось': 'залишилося',
  // Insights, mono-insights.ts.
  'прочее': 'інше',
  'втрое больше обычного здесь': 'втричі більше за звичайне тут',
};

/** The same keys for a Russian dictionary, where each phrase is already itself. */
export const RU_COMMON: Record<string, string> = Object.fromEntries(
  Object.keys(UK_COMMON).map((phrase) => [phrase, phrase]),
);
