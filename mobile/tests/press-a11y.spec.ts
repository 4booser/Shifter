/// <reference types="node" />
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { Pressable, Text } from 'react-native-web';
import ts from 'typescript';
import { describe, expect, it } from 'vitest';

import { pressA11y } from '@/lib/press-a11y';

/**
 * What the app's pressable controls say to a screen reader.
 *
 * Press, the control almost every button in the app is made of, set no role,
 * so VoiceOver read a label with no «button» after it and the web build drew a
 * bare <div tabindex="0">. Segments and chips showed which one was picked by
 * colour alone, and sixty-two icon buttons had no name at all.
 */
describe('a pressable control', () => {
  it('is a button unless it says otherwise', () => {
    expect(pressA11y({})).toEqual({ role: 'button' });
    expect(pressA11y({ role: 'link' }).role).toBe('link');
  });

  it('carrying a choice, is a radio button that says whether it is the one picked', () => {
    // Not a tab: iOS has no trait for one, and a «tab» there is read with no
    // «button» after it; for a radio React Native adds «radio button, checked».
    expect(pressA11y({ selected: true })).toEqual({ role: 'radio', 'aria-checked': true });
    expect(pressA11y({ selected: false })).toEqual({ role: 'radio', 'aria-checked': false });
  });

  it('switched on or off by itself, is a checkbox', () => {
    expect(pressA11y({ checked: true })).toEqual({ role: 'checkbox', 'aria-checked': true });
  });

  it('passes its name and hint through', () => {
    expect(pressA11y({ accessibilityLabel: 'Закрыть', accessibilityHint: 'К календарю' })).toEqual({
      role: 'button',
      accessibilityLabel: 'Закрыть',
      accessibilityHint: 'К календарю',
    });
  });

  // The props are only worth anything if the renderer keeps them: the web
  // build dropped accessibilityState, which is why these are aria-* props.
  const drawn = (props: object) =>
    renderToStaticMarkup(createElement(Pressable, props, createElement(Text, null, 'Месяц')));

  it('reaches the web build with its role and its choice', () => {
    expect(drawn(pressA11y({}))).toContain('role="button"');

    const picked = drawn(pressA11y({ selected: true }));

    expect(picked).toContain('role="radio"');
    expect(picked).toContain('aria-checked="true"');
    expect(drawn(pressA11y({ checked: false }))).toContain('aria-checked="false"');
    expect(drawn(pressA11y({ accessibilityLabel: 'Закрыть' }))).toContain('aria-label="Закрыть"');
  });
});

const SRC = join(import.meta.dirname, '..', 'src');

const screens = (): string[] => {
  const found: string[] = [];
  const walk = (dir: string) => {
    for (const name of readdirSync(dir)) {
      const path = join(dir, name);

      if (statSync(path).isDirectory()) walk(path);
      else if (name.endsWith('.tsx')) found.push(path);
    }
  };

  walk(SRC);

  return found;
};

/** Every <Press> in the app, with what the checks below need to know about it. */
const presses = () => {
  const found: { where: string; props: string[]; text: boolean; lit: boolean }[] = [];

  for (const path of screens()) {
    const file = ts.createSourceFile(path, readFileSync(path, 'utf8'), ts.ScriptTarget.Latest, true, ts.ScriptKind.TSX);

    const visit = (node: ts.Node) => {
      const open = ts.isJsxElement(node) ? node.openingElement : ts.isJsxSelfClosingElement(node) ? node : null;

      if (open !== null && open.tagName.getText() === 'Press') {
        const attributes = open.attributes.properties;
        const props = attributes.filter(ts.isJsxAttribute).map((attribute) => attribute.name.getText());

        if (attributes.some(ts.isJsxSpreadAttribute)) props.push('...');

        // Text inside names the control — unless all it says is an arrow or a
        // plus, which a screen reader reads out as «single right angle quote».
        let text = false;
        const wordy = (said: string) => /[\p{L}\p{N}]/u.test(said);
        const read = (child: ts.Node) => {
          if (ts.isJsxText(child) && wordy(child.text)) text = true;

          const tag = ts.isJsxElement(child)
            ? child.openingElement.tagName.getText()
            : ts.isJsxSelfClosingElement(child)
              ? child.tagName.getText()
              : '';

          if (['Text', 'Animated.Text', 'Roll'].includes(tag)) {
            const inside = ts.isJsxElement(child) ? [...child.children] : [];
            const symbol =
              inside.length > 0 &&
              inside.every((part) => ts.isJsxText(part)) &&
              !inside.some((part) => wordy(part.getText()));

            if (!symbol) text = true;
          }

          ts.forEachChild(child, read);
        };

        if (ts.isJsxElement(node)) node.children.forEach(read);

        // A style switched on by a condition — `picked && styles.chipOn` — is a
        // choice shown by colour, and a screen reader cannot see colour.
        const style = attributes.find(
          (attribute) => ts.isJsxAttribute(attribute) && attribute.name.getText() === 'style',
        );
        const lit =
          style !== undefined &&
          /(&&|\?)\s*styles\.\w+(On|Active|Picked|Selected|Chosen|Current|Here|Now|Today)\b/.test(style.getText());

        found.push({
          where: `${path.slice(SRC.length + 1)}:${file.getLineAndCharacterOfPosition(open.getStart()).line + 1}`,
          props,
          text,
          lit,
        });
      }

      ts.forEachChild(node, visit);
    };

    visit(file);
  }

  return found;
};

describe('the controls in the app', () => {
  it('are many enough that this is reading them', () => {
    expect(presses().length).toBeGreaterThan(300);
  });

  it('all have a name: text inside, or a label for an icon', () => {
    const nameless = presses()
      .filter((press) => !press.text && !press.props.includes('accessibilityLabel') && !press.props.includes('...'))
      .map((press) => press.where);

    expect(nameless).toEqual([]);
  });

  it('say which one is picked where colour shows it', () => {
    const silent = presses()
      .filter((press) => press.lit)
      .filter((press) => !['selected', 'checked', 'role'].some((prop) => press.props.includes(prop)))
      .map((press) => press.where);

    expect(silent).toEqual([]);
  });
});
