/**
 * The performance budget, enforced where it is spent.
 *
 * Every exported page lists the scripts it loads; this sums their raw bytes
 * and fails the build when a page grows past its allowance. The numbers are
 * deliberately snug — about 15% over today's heaviest — so a stray library
 * import shows up as a red build instead of as a slower phone.
 */
import { readFileSync, readdirSync, statSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const OUT = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'out');

// Bytes of JavaScript each page may load: today's weight plus 15%. There is
// no default on purpose — a new page fails until somebody grants it a line
// here, which is the moment its weight becomes a decision.
const BUDGETS = {
  '404': 677_888,
  '_not-found': 677_888,
  'account': 1_096_704,
  'assistant': 1_063_936,
  'bank': 1_325_056,
  'compare': 1_074_176,
  'contract': 1_057_792,
  'cv': 1_060_864,
  'dashboard': 1_511_424,
  'gigs': 1_114_112,
  'index': 1_035_264,
  'join': 957_440,
  'login': 980_992,
  'payouts': 1_130_496,
  'payslip': 1_059_840,
  'register': 980_992,
  'report': 1_114_112,
  'reset': 966_656,
  'roadmap': 702_464,
  // Positions, opening hours and working days: the settings dialog loads on
  // demand, but the person form's working days and own hours, the fill menu
  // and the shared roster rules ride with the page (+40 kB). The money and
  // shift-window rules the server and the phone are checked against, from
  // shared/, ride with it too (+2 kB). The tab bar's «More» sheet and the
  // header's «More» menu ride with every page's shell, and this page had the
  // least room for them (+2 kB).
  // Fields with their own error words and a custom accent that lightens
  // itself on a dark ground ride with every page too (+4 kB, the two
  // batches together came to a little over 2 kB more than either alone).
  // The error boundaries every page rides with (app/error.tsx and
  // app/global-error.tsx are loaded beside each page), the read layer that
  // shares and keeps reads, and the load states of the frame (+10 kB).
  'roster': 884_736,
  'schedule': 1_147_904,
  'stats': 1_181_696,
  'status': 968_704,
  'team': 1_063_936,
  // The landing in Ukrainian: the same page as 'index' with the other
  // language's words, which arrive in the HTML rather than in a script.
  'uk': 1_035_264,
  'webhooks': 1_073_152,
  'whats-new': 1_057_792,
  'wrapped': 1_103_872,
};

const failures = [];
const rows = [];

for (const file of readdirSync(OUT)) {
  if (!file.endsWith('.html')) continue;

  const name = file.replace(/\.html$/, '');
  const html = readFileSync(path.join(OUT, file), 'utf8');
  const sources = [...new Set([...html.matchAll(/src="(\/_next\/[^"]+\.js)"/g)].map((m) => m[1]))];

  let total = 0;

  for (const source of sources) {
    total += statSync(path.join(OUT, source)).size;
  }

  const budget = BUDGETS[name];

  if (budget === undefined) {
    failures.push(`${name}: new page — grant it a budget line in scripts/budget.mjs`);
    continue;
  }

  rows.push({ page: name, kb: Math.round(total / 1024), budget: Math.round(budget / 1024) });

  if (total > budget) failures.push(`${name}: ${Math.round(total / 1024)} kB > ${Math.round(budget / 1024)} kB`);
}

rows.sort((a, b) => b.kb - a.kb);
for (const row of rows.slice(0, 8)) {
  console.log(`${String(row.kb).padStart(5)} kB / ${row.budget} kB  ${row.page}`);
}

if (failures.length > 0) {
  console.error('\nOver budget:\n' + failures.join('\n'));
  process.exit(1);
}

console.log(`\nAll ${rows.length} pages within budget.`);
