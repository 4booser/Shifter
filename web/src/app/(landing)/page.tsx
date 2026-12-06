import { Landing } from '@/components/landing/landing';
import { landingScript } from '@/components/landing/paths';
import { landingMetadata } from '@/components/landing/meta';
import RU from '@/components/landing/words.ru';

export const metadata = landingMetadata('ru');

/**
 * The shop window, in Russian. Drawn at build time, not after the app has
 * fetched its dictionary: a visitor, a search engine and a link preview all
 * read the page in the HTML itself.
 */
export default function Home() {
  return (
    <>
      <script dangerouslySetInnerHTML={{ __html: landingScript('ru') }} />
      <Landing lang="ru" words={RU} />
    </>
  );
}
