/** The languages the landing is written in, each at an address of its own. */
export type LandingLang = 'ru' | 'uk';

/** Where each language's landing lives. */
export const LANDING_PATHS: Record<LandingLang, string> = { ru: '/', uk: '/uk' };

/** Whether an address is one of the landings, which draw before the app's dictionary is fetched. */
export function isLanding(path: string | null): boolean {
  return path === LANDING_PATHS.ru || path === LANDING_PATHS.uk;
}

/**
 * The script the page runs before it is drawn: somebody signed in goes on to
 * their calendar, and a visitor who reads Ukrainian — by their own choice
 * earlier, or by the browser's languages — is sent to the Ukrainian page.
 * Only from the Russian one: the Ukrainian address is a choice already.
 * The document takes the page's language at once, which the static HTML
 * cannot say for itself under the app's shared root.
 */
export function landingScript(lang: LandingLang): string {
  const choose =
    lang === 'ru'
      ? `var s={};try{s=JSON.parse(localStorage.getItem('shifter.settings')||'{}')||{}}catch(e){}` +
        `var l=s.language;if(!l){var n=navigator.languages||[navigator.language||''];` +
        `for(var i=0;i<n.length;i++){var t=String(n[i]).slice(0,2).toLowerCase();if(t==='ru'||t==='uk'){l=t;break}}}` +
        `if(l==='uk'){location.replace('${LANDING_PATHS.uk}');return}`
      : '';

  // The server hands this same file to addresses it does not know, and the
  // offline worker to pages it has not kept; there it is not the landing,
  // and sending somebody on from there would take them away from where
  // they were going.
  const own = LANDING_PATHS[lang];

  return (
    `(function(){if((location.pathname.replace(/\\/$/,'')||'/')!=='${own}')return;` +
    `document.documentElement.lang='${lang}';` +
    `try{if(localStorage.getItem('shifter.session')){location.replace('/dashboard');return}${choose}}catch(e){}})()`
  );
}
