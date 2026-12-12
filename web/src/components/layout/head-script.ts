/**
 * What the document's head runs before anything is drawn.
 *
 * Kept as a string built here rather than written into the layout so a test
 * can run it against a made-up browser: it decides what a visitor sees first,
 * and nothing else checks it before a phone does.
 */

/**
 * Where the dictionaries' chunks are named. The bundler hashes their file
 * names, and only the finished export knows them, so scripts/first-paint.mjs
 * writes them into each page's head as `<meta name="shifter-dictionary-ru">`
 * and `-uk`, ahead of this script. Not into the script itself: the page's
 * payload carries the script too, measured to the byte, and a word changed
 * inside it breaks the page. Without them — `next dev`, say — nothing is
 * fetched.
 *
 * The address is written without its `/_next/` and put together here. The
 * service worker keeps, for offline, every `/_next/static/…` file a page's
 * HTML names; written whole, both languages would be downloaded by every
 * reader, English ones included.
 */
export const DICTIONARY_META = 'shifter-dictionary-';

/**
 * Where the build puts the words of the page it drew, for the readers it did
 * not draw it for: `<script type="application/json" id="…">` in the head,
 * written by scripts/first-paint.mjs as `{"uk": {"Войти": "Увійти", …},
 * "en": {…}}`. Every Russian string in the page's #prepaint is a key, and a
 * language is there only if all of them have a translation.
 *
 * That is the page's critical dictionary: a few hundred bytes of the HTML
 * the reader already has, rather than the whole app's dictionary behind the
 * page's scripts. With it the page is put into the reader's language before
 * it is first shown, and the reader of Ukrainian or English sees the form as
 * soon as the reader of Russian does. Without it — a page whose words the
 * build could not all match, or `next dev` — the page stays covered until the
 * app draws it, as before.
 */
export const PREPAINT_WORDS = 'shifter-prepaint-words';

/** Errors from before React exists, collected for reportCollectedErrors. */
const ERRORS =
  `window.__errs=[];addEventListener('error',function(e){if(window.__errs.length>20)return;window.__errs.push(String(e.message)+' @ '+String(e.filename).split('/').pop()+':'+e.lineno)});` +
  `addEventListener('unhandledrejection',function(e){if(window.__errs.length>20)return;window.__errs.push('rej: '+String(e.reason && e.reason.stack || e.reason).slice(0,500))});`;

/*
 * First paint must not flash the wrong palette: the stored settings are
 * applied before React exists. A picked accent waits for the app on a dark
 * ground, where it is lightened before it is shown, and the default is never
 * written: the theme carries its own. Density, motion and glass too, as
 * bindSettingsToDocument writes them: the page the build drew is on screen
 * before the app, and should already be laid out and moving the reader's way.
 */
const THEME =
  `try{var s=JSON.parse(localStorage.getItem('shifter.settings')||'{}');var r=document.documentElement;r.dataset.theme=s.theme||'system';` +
  `var d=/^(dark|night|ocean|plum|gradient)$/.test(r.dataset.theme)||(r.dataset.theme==='system'&&matchMedia('(prefers-color-scheme: dark)').matches);` +
  `if(s.accent&&!d&&String(s.accent).toUpperCase()!=='#4F46E5'){r.style.setProperty('--accent',s.accent)}` +
  `if(s.fontScale){r.style.setProperty('--font-size',s.fontScale+'px')}` +
  `if(s.roundness){r.style.setProperty('--radius',s.roundness+'px');r.style.setProperty('--radius-lg',(s.roundness+4)+'px')}` +
  `if(s.density==='compact'||s.density==='comfortable'){r.dataset.density=s.density}` +
  `if(s.reduceMotion===true){r.dataset.motion='reduced';r.style.setProperty('--motion','0')}else if(typeof s.motionSpeed==='number'){r.style.setProperty('--motion',String(s.motionSpeed))}` +
  `if(s.glass===true){r.dataset.glass='on'}}catch(e){}`;

/*
 * The reader's language, by the rules the settings store reads it with
 * (lib/settings/store.ts): a stored choice of a language the app speaks,
 * else the browser's first Russian or Ukrainian, else English; a settings
 * entry that does not parse is English. Three things follow from it before the first frame:
 *
 * - the document says which language it is in;
 * - the page the build drew (in Russian, see PRERENDER_LANGUAGE) is covered
 *   for anybody else, and once the HTML is all in, put into their language
 *   with the page's own words (SPEAK, below) and uncovered; a page without
 *   them stays covered until the app draws it in theirs;
 * - the app's dictionary for that language starts loading now, beside the
 *   page's own scripts, instead of after all of them have run. Not on the
 *   landings, which carry their own words and never load it, and not for
 *   English, which has none.
 */
/*
 * The page the build drew, put into the reader's language (`l`) with the
 * words the build wrote beside it (PREPAINT_WORDS), and uncovered when every
 * Russian string in it found its translation. Text and the attributes a
 * reader sees or hears (placeholder, aria-label, title, alt) are matched
 * whole, as each string was drawn, with the spaces around it kept. A string
 * in Cyrillic that is not in the list leaves the page covered: half a page
 * in Russian is worse than a moment more of waiting. React never reads what
 * is inside #prepaint, so changing it here causes no quarrel at hydration.
 */
const SPEAK =
  `var b=document.getElementById('prepaint'),e=document.getElementById('${PREPAINT_WORDS}'),w=null,ok=true;` +
  `try{w=e&&JSON.parse(e.textContent||'')[l]}catch(x){}if(!b||!w)return;` +
  `var y=/[\\u0400-\\u04ff]/,a=['placeholder','aria-label','title','alt'];` +
  `function g(s){var t=s.trim();if(!t)return s;if(Object.prototype.hasOwnProperty.call(w,t)){var v=w[t];return s.replace(t,function(){return v})}if(y.test(t))ok=false;return s}` +
  `(function f(n){var c=n.childNodes;for(var i=0;i<c.length;i++){var d=c[i],o,v;` +
  `if(d.nodeType===3){o=d.data;v=g(o);if(v!==o)d.data=v}` +
  `else if(d.nodeType===1&&d.tagName!=='SCRIPT'&&d.tagName!=='STYLE'){for(var j=0;j<a.length;j++){o=d.getAttribute(a[j]);if(o!==null){v=g(o);if(v!==o)d.setAttribute(a[j],v)}}f(d)}}})(b);` +
  `if(ok)r.removeAttribute('data-prepaint')`;

const LANGUAGE =
  `(function(){var r=document.documentElement,l,g='en',raw=null;` +
  `try{raw=localStorage.getItem('shifter.settings')}catch(e){}` +
  `var n=navigator.languages||[navigator.language||''];` +
  `for(var i=0;i<n.length;i++){var t=String(n[i]).slice(0,2).toLowerCase();if(t==='ru'||t==='uk'){g=t;break}}` +
  `if(raw){try{var v=JSON.parse(raw);l=v&&v.language;if(l!=='en'&&l!=='ru'&&l!=='uk')l=g}catch(e){l='en'}}else{l=g}` +
  `r.lang=l;` +
  `if(l!=='ru'){r.setAttribute('data-prepaint','covered');document.addEventListener('DOMContentLoaded',function(){${SPEAK}})}` +
  `var p=location.pathname.replace(/\\/$/,'')||'/';if(p==='/'||p==='/uk')return;` +
  `if(l==='en')return;var m=document.querySelector('meta[name="${DICTIONARY_META}'+l+'"]'),h=m&&m.getAttribute('content');if(!h||!/^static\\/chunks\\/[\\w.-]+\\.js$/.test(h))return;` +
  `var k=document.createElement('link');k.rel='preload';k.as='script';k.href='/_next/'+h;document.head.appendChild(k)})();`;

export function headScript(): string {
  return ERRORS + THEME + LANGUAGE;
}
