import { Landing } from '@/components/landing/landing';
import { landingScript } from '@/components/landing/paths';
import { landingMetadata } from '@/components/landing/meta';
import UK from '@/components/landing/words.uk';

export const metadata = landingMetadata('uk');

/** The shop window, in Ukrainian, at an address of its own. */
export default function HomeUk() {
  return (
    <>
      <script dangerouslySetInnerHTML={{ __html: landingScript('uk') }} />
      <Landing lang="uk" words={UK} />
    </>
  );
}
