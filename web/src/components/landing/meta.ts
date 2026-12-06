import type { Metadata } from 'next';

import type { LandingLang } from './paths';

/** What a search result and a shared link say about each landing, in its own language. */
const SAID: Record<LandingLang, { title: string; description: string; locale: string }> = {
  ru: {
    title: 'Shifter — смены, деньги и команда под контролем',
    description:
      'Календарь для тех, кто живёт сменами: часы, ставки, чаевые, ночные и переработки считаются сами, а выплаты сверяются с расчётом.',
    locale: 'ru_RU',
  },
  uk: {
    title: 'Shifter — зміни, гроші й команда під контролем',
    description:
      'Календар для тих, хто живе змінами: години, ставки, чайові, нічні й переробки рахуються самі, а виплати звіряються з розрахунком.',
    locale: 'uk_UA',
  },
};

/**
 * The head of a landing: its title and description, the link card, and the
 * other language's address, so a search engine shows each reader their own.
 */
export function landingMetadata(lang: LandingLang): Metadata {
  const said = SAID[lang];
  const path = lang === 'ru' ? '/' : '/uk';
  const other: LandingLang = lang === 'ru' ? 'uk' : 'ru';

  return {
    metadataBase: new URL('https://www.shifter.ink'),
    title: said.title,
    description: said.description,
    alternates: { canonical: path, languages: { ru: '/', uk: '/uk', 'x-default': '/' } },
    openGraph: {
      type: 'website',
      siteName: 'Shifter',
      url: path,
      title: said.title,
      description: said.description,
      locale: said.locale,
      alternateLocale: SAID[other].locale,
      // A JPEG, not the page's WebP: the link cards of every messenger read it.
      images: [{ url: '/landing/og.jpg', width: 1200, height: 629 }],
    },
  };
}
