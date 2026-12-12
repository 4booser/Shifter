/// <reference types="node" />
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

import ts from 'typescript';
import { describe, expect, it } from 'vitest';

import { UK } from '@/lib/i18n/uk';

/*
 * Two roots, because the phrases the app says are not all written inside it.
 * The shared arithmetic emits a few as data — «втрое больше обычного здесь»
 * is a reason a bank insight carries, translated where it is drawn — and with
 * only src/ scanned those entries read as phrases the app no longer says.
 */
const ROOTS = [
  join(import.meta.dirname, '..', 'src'),
  join(import.meta.dirname, '..', '..', 'shared'),
];

/** The specs of shared/: their Russian is test data, not something the app says. */
const SHARED_SPECS = join(import.meta.dirname, '..', '..', 'shared', 'tests');

const sources = (): string[] => {
  const found: string[] = [];
  const walk = (dir: string) => {
    for (const name of readdirSync(dir)) {
      const path = join(dir, name);

      if (path === SHARED_SPECS) continue;
      if (statSync(path).isDirectory()) walk(path);
      else if (name.endsWith('.ts') || name.endsWith('.tsx')) found.push(path);
    }
  };

  for (const root of ROOTS) walk(root);

  return found;
};

/**
 * Phrases handed to t() as a literal — the ones that certainly need an entry —
 * and to tf(), whose phrase comes first and its figures after a comma.
 */
const asked = (): Set<string> => {
  const found = new Set<string>();
  const call =
    /\bt\(\s*'((?:[^'\\]|\\.)*)'\s*\)|\bt\(\s*"((?:[^"\\]|\\.)*)"\s*\)|\btf\(\s*'((?:[^'\\]|\\.)*)'\s*,/g;

  for (const path of sources()) {
    if (path.endsWith(join('lib', 'i18n', 'uk.ts'))) continue;

    for (const match of readFileSync(path, 'utf8').matchAll(call)) {
      const raw = match[1] ?? match[2] ?? match[3];

      found.add(raw.replace(/\\'/g, "'").replace(/\\\\/g, '\\'));
    }
  }

  return found;
};

const CYRILLIC = /[а-яА-ЯёЁіІїЇєЄґҐ]/;

/** Whether a node sits inside a call to the translator. */
const translated = (node: ts.Node): boolean => {
  for (let up = node.parent; up !== undefined; up = up.parent) {
    if (ts.isCallExpression(up) && ts.isIdentifier(up.expression) && ['t', 'tf'].includes(up.expression.text)) {
      return true;
    }
  }

  return false;
};

/**
 * Whether a string literal ends up on screen as it is: a JSX child or prop,
 * possibly behind a condition or a fallback. A literal anywhere else may be a
 * key a label table hands to t() later, which this cannot follow.
 */
const shownAsIs = (node: ts.Node): boolean => {
  let child = node;
  let up = node.parent;

  while (
    up !== undefined &&
    (ts.isParenthesizedExpression(up) ||
      (ts.isConditionalExpression(up) && up.condition !== child) ||
      (ts.isBinaryExpression(up) &&
        [
          ts.SyntaxKind.QuestionQuestionToken,
          ts.SyntaxKind.BarBarToken,
          ts.SyntaxKind.AmpersandAmpersandToken,
        ].includes(up.operatorToken.kind)))
  ) {
    child = up;
    up = up.parent;
  }

  return up !== undefined && (ts.isJsxAttribute(up) || ts.isJsxExpression(up));
};

/**
 * Russian that reaches the screen without passing the dictionary: text written
 * straight into JSX, a template string with words in its fixed parts, a
 * literal handed to a prop. None of it is visible to the checks on t() above,
 * which is how a Ukrainian screen used to keep forty Russian phrases.
 */
const untranslated = (): string[] => {
  const found: string[] = [];

  for (const path of sources()) {
    if (path.endsWith(join('lib', 'i18n', 'uk.ts')) || !path.includes(`${join('mobile', 'src')}`)) continue;

    const text = readFileSync(path, 'utf8');
    const file = ts.createSourceFile(
      path,
      text,
      ts.ScriptTarget.Latest,
      true,
      path.endsWith('.tsx') ? ts.ScriptKind.TSX : ts.ScriptKind.TS,
    );
    const where = (node: ts.Node, said: string) =>
      `${path.slice(path.indexOf(join('mobile', 'src')))}:${file.getLineAndCharacterOfPosition(node.getStart()).line + 1} ${said.trim().replace(/\s+/g, ' ').slice(0, 60)}`;

    const visit = (node: ts.Node) => {
      if (ts.isJsxText(node) && CYRILLIC.test(node.text)) found.push(where(node, node.text));

      const fixed = ts.isTemplateExpression(node)
        ? [node.head.text, ...node.templateSpans.map((span) => span.literal.text)]
        : ts.isNoSubstitutionTemplateLiteral(node)
          ? [node.text]
          : [];

      if (fixed.some((part) => CYRILLIC.test(part)) && !translated(node)) {
        found.push(where(node, node.getText()));
      }

      if (ts.isStringLiteral(node) && CYRILLIC.test(node.text) && shownAsIs(node)) {
        found.push(where(node, node.text));
      }

      ts.forEachChild(node, visit);
    };

    visit(file);
  }

  return found;
};

/*
 * Russian that is not a phrase to translate, and why. Everything else in the
 * app that is written in Cyrillic is something it may show.
 */
const NOT_PHRASES: { file: string; why: string }[] = [
  // Word stems the dictation parser matches, in both languages at once.
  { file: join('lib', 'phrase.ts'), why: 'parser stems' },
];

/** Each language is named in itself on the language switch. */
const ENDONYMS = new Set(['Русский', 'Українська']);

/**
 * Russian literals with no Ukrainian entry, wherever they are written.
 *
 * A label table read later as t(TABLE[key]) is invisible to the checks on
 * t() above, and a table value nobody translated fell back to Russian on a
 * Ukrainian screen: the trades on the gigs board, the zones in the day editor,
 * the periods offered for the income statement.
 */
const withoutEntry = (): string[] => {
  const found: string[] = [];

  for (const path of sources()) {
    if (!path.includes(join('mobile', 'src')) || path.endsWith(join('lib', 'i18n', 'uk.ts'))) continue;
    if (NOT_PHRASES.some(({ file }) => path.endsWith(file))) continue;

    const file = ts.createSourceFile(path, readFileSync(path, 'utf8'), ts.ScriptTarget.Latest, true,
      path.endsWith('.tsx') ? ts.ScriptKind.TSX : ts.ScriptKind.TS);

    const visit = (node: ts.Node) => {
      if (
        (ts.isStringLiteral(node) || ts.isNoSubstitutionTemplateLiteral(node)) &&
        CYRILLIC.test(node.text) &&
        UK[node.text] === undefined &&
        !ENDONYMS.has(node.text) &&
        // A key of an object is a name in code, not something shown.
        !(ts.isPropertyAssignment(node.parent) && node.parent.name === node)
      ) {
        found.push(`${path.slice(path.indexOf(join('mobile', 'src')))}: ${node.text}`);
      }

      ts.forEachChild(node, visit);
    };

    visit(file);
  }

  return found;
};

/**
 * Every Russian string anywhere in the source.
 *
 * Some phrases reach t() through a variable — a label table read as
 * t(KINDS[row.kind]) — and no amount of reading the source will pair those
 * up. What can still be checked is the weaker and more useful thing: that a
 * phrase in the dictionary exists in the app at all.
 */
const written = (): Set<string> => {
  const found = new Set<string>();
  const literal = /'((?:[^'\\\n]|\\.)*)'|"((?:[^"\\\n]|\\.)*)"/g;
  const cyrillic = /[а-яА-ЯёЁ]/;

  for (const path of sources()) {
    if (path.endsWith(join('lib', 'i18n', 'uk.ts'))) continue;

    for (const match of readFileSync(path, 'utf8').matchAll(literal)) {
      const raw = match[1] ?? match[2];

      if (raw !== undefined && cyrillic.test(raw)) {
        found.add(raw.replace(/\\'/g, "'").replace(/\\\\/g, '\\'));
      }
    }
  }

  return found;
};

/**
 * A dictionary drifts in two directions and both are quiet. A phrase changed
 * in the source falls back to Russian and nobody notices; a phrase deleted
 * from the source stays in the dictionary forever and the next person to read
 * it believes the app still says it.
 */
describe('the Ukrainian dictionary', () => {
  it('has every phrase the app asks for', () => {
    const missing = [...asked()].filter((phrase) => UK[phrase] === undefined);

    expect(missing.sort()).toEqual([]);
  });

  it('has no phrase the app no longer says', () => {
    const wanted = written();
    const stale = Object.keys(UK).filter((phrase) => !wanted.has(phrase));

    expect(stale.sort()).toEqual([]);
  });

  it('has an entry for every Russian phrase the app holds, in a table or not', () => {
    expect(withoutEntry()).toEqual([]);
  });

  it('keeps the holes of a phrase with figures in it', () => {
    // A translation that renamed {sum} would show the raw braces.
    const holes = (phrase: string) => [...phrase.matchAll(/\{(\w+)\}/g)].map((hole) => hole[1]).sort();
    const moved = Object.entries(UK)
      .filter(([key, value]) => holes(key).join() !== holes(value).join())
      .map(([key]) => key);

    expect(moved).toEqual([]);
  });

  it('is the only way Russian reaches the screen', () => {
    expect(untranslated()).toEqual([]);
  });

  it('writes no date through a hard-coded locale', () => {
    // Dates come from the tables in lib/calendar.ts through t(); Intl handed
    // 'ru' printed Russian months on a Ukrainian screen.
    const pinned = sources()
      .filter((path) => path.includes(join('mobile', 'src')))
      .filter((path) =>
        /toLocale\w*String\(\s*(['"]|undefined)|Intl\.(DateTimeFormat|NumberFormat)\(\s*['"]/.test(
          readFileSync(path, 'utf8'),
        ),
      );

    expect(pinned).toEqual([]);
  });

  it('never answers with the Russian it was given', () => {
    // A key whose translation is the key is a phrase somebody skipped. Words
    // that are genuinely the same in both languages are listed here on
    // purpose, so skipping one is never mistaken for one of them.
    const same = new Set([
      'Аванс', 'Банк', 'Бар', 'Готово', 'Замок', 'Логін', 'Пароль', 'Токен',
      'Телефон', 'Телеграм', 'Форма', 'Хостес', 'Кухня', 'Зал', 'Станція',
      'Статистика', 'Менеджер', 'Медкнижка', 'Санмінімум', 'Сертифікат',
      'Транспорт', 'Інструмент', 'Премія', 'Права', 'Дозвіл', 'Ставка',
      'Множник', 'Число', 'Назва', 'Значок', 'Колір', 'Список', 'Аналіз',
      'Дошка', 'Біржа', 'Бій', 'Передача', 'Підсобка', 'Кешбек', 'Фриланс',
      'Мартіні', 'Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Я', 'День', 'Місце',
      'Перерва', 'Дорога', 'Розрахунок', 'Нестача', 'Запізнення', 'Продажі',
      'Проїзд', 'Прострочено', 'Переплата', 'Недоплачено', 'Надбавки',
      'Нічні', 'Понаднормові', 'Питання', 'Помічник', 'Скасувати', 'Назад',
      'Внести', 'Записати', 'Позначити', 'Зняти', 'Прибрати', 'Поставити',
      'Роздати', 'Беру', 'Можу', 'Плани', 'план', 'ставка', 'раз', 'день',
      'сьогодні', 'відсоток', 'Відсоток', 'Дії', 'Дні', 'До', 'Коли',
      'Скільки', 'Стільки', 'Зміни', 'Зміна', 'зміна', 'зміни', 'Календар',
      'Графік', 'Виплати', 'Підробітки', 'Спільна каса', 'Опора закладу',
      'Тверда рука', 'Залізна зміна', 'Легенда залу', 'Улюблена зміна',
      'Тільки почали', 'Входите в ритм', 'Відпочинок', 'Кавомолка',
      // The same word in both languages, or a bare suffix with nothing to
      // translate in it.
      '/день', '/місяць', '/тиждень', 'Ввести код', 'Ночей', 'без ставки', 'фриланс',
      'Тип', 'весь день', 'Кому', 'За', 'дорога', 'форма', 'Ок', 'Гостей', 'на', 'Записано',
      'Люди', 'Команда', 'менеджер', 'Причина',
      'замок', 'код', 'план {sum}', 'без дороги {rate}',
      // Abbreviations and endings that carry no word to translate.
      'го', 'дн.', 'с', 'с.', 'пн', 'вт', 'ср', 'чт', 'пт', 'сб', 'Банки',
      // Thousands, «1,2к», read the same way in both.
      'к',
      // Trades and a hall's corners that are the same word in Ukrainian.
      'Банкет', 'су-шеф', 'бармен', 'барбек', 'бариста', 'раннер', 'хостес', 'гриль',
      'сушист', 'кондитер', 'кейтеринг', 'промоутер',
      // Said as the site says them, where the site's Ukrainian is the Russian
      // word as it is (web/tests/uk-agreement.spec.ts).
      'CSV бухгалтеру', 'На руки', 'Темп', 'не записано',
    ]);

    const untranslated = Object.entries(UK)
      .filter(([key, value]) => key === value && !same.has(value))
      .map(([key]) => key);

    expect(untranslated.sort()).toEqual([]);
  });
});
