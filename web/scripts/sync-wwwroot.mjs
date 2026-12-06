// Copies the static export into the API's wwwroot, replacing what was there.
// A script rather than a shell line so it works the same on the Windows
// machines `dotnet publish` sometimes runs on.
import { cpSync, rmSync, existsSync, readFileSync, readdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.dirname(path.dirname(fileURLToPath(import.meta.url)));
const out = path.join(root, 'out');
const wwwroot = path.join(path.dirname(root), 'server', 'wwwroot');

if (!existsSync(out)) {
  console.error('No out/ directory — did `next build` run?');
  process.exit(1);
}

// The commit the bundle was built from, which a crash report and every request
// to the server name. Asked for and missing from the bundle, the build stops
// here rather than ship a site that calls itself «dev» from every tab.
const build = (process.env.NEXT_PUBLIC_BUILD ?? '').trim();

/** Whether any script under `dir` carries `text`. */
function carries(dir, text) {
  return readdirSync(dir, { withFileTypes: true }).some((entry) => {
    const at = path.join(dir, entry.name);

    if (entry.isDirectory()) return carries(at, text);

    return entry.name.endsWith('.js') && readFileSync(at, 'utf8').includes(text);
  });
}

if (build !== '' && !carries(path.join(out, '_next', 'static'), build)) {
  console.error(`NEXT_PUBLIC_BUILD=${build} was set, and the bundle does not carry it.`);
  process.exit(1);
}

rmSync(wwwroot, { recursive: true, force: true });
cpSync(out, wwwroot, { recursive: true });

// The service worker's death certificate: every deploy stamps a fresh build
// id into its cache names, so the previous worker's caches are swept on the
// first activation. An unstamped worker is exactly the one that survived
// three deploys.
const sw = path.join(wwwroot, 'sw.js');

if (existsSync(sw)) {
  const stamp = Date.now().toString(36);

  writeFileSync(sw, readFileSync(sw, 'utf8').replaceAll('__BUILD__', stamp));
  console.log(`Stamped sw.js with build ${stamp}`);
}

console.log(`Copied ${out} -> ${wwwroot}${build === '' ? '' : ` (build ${build})`}`);
