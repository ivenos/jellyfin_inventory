// Writes Jellyfin.Plugin.Inventory/LanguageNames.json: the native and English CLDR names of the languages in
// Jellyfin's list that Jellyfin's own lookup doesn't resolve, keyed by the code the plugin keeps.
import { readFileSync, writeFileSync } from 'node:fs';

const project = 'Jellyfin.Plugin.Inventory';
const [major, minor] = readFileSync(`${project}/${project}.csproj`, 'utf8').match(/"Jellyfin\.Controller" Version="([^"]+)"/)[1].split('.');
const url = `https://raw.githubusercontent.com/jellyfin/jellyfin/v${major}.${minor}/Emby.Server.Implementations/Localization/iso6392.txt`;
const response = await fetch(url);
if (!response.ok) { throw new Error(`${url}: ${response.status}`); }
const rows = (await response.text()).split('\n').filter((l) => l.trim()).map((l) => l.split('|')).filter((p) => p[3].trim());
const same = (a, b) => a.toLowerCase() === b.toLowerCase();
const exact = (name) => rows.find((p) => [p[3], p[0], p[1], p[2]].some((field) => field && same(field, name)));
const parts = (name) => new Set(rows.filter((p) => !p[2].includes('-') && p[3].split(';').some((part) => same(part.trim(), name))).map((p) => p[0]));
const english = new Intl.DisplayNames(['en'], { type: 'language', fallback: 'none' });
// Withdrawn from ISO 639, but older files still carry them.
const withdrawn = ['in', 'iw', 'jaw', 'ji', 'jw', 'mo', 'mol', 'scc', 'scr'];
const lines = [];
const seen = new Set();
for (const [code, , tag] of rows.filter((p) => /^[a-z]{2}$/.test(p[2])).sort((a, b) => (a[0] < b[0] ? -1 : 1))) {
    if (seen.has(code) || Intl.getCanonicalLocales(tag)[0] !== tag) { continue; }
    seen.add(code);
    const names = Intl.DisplayNames.supportedLocalesOf([tag]).length ? [new Intl.DisplayNames([tag], { type: 'language', fallback: 'none' }).of(tag)] : [];
    names.push(english.of(tag), ...withdrawn.filter((old) => Intl.getCanonicalLocales(old)[0] === tag));
    const kept = names.filter(Boolean).map((name) => name.normalize())
        .filter((name, at, all) => all.findIndex((other) => same(other, name)) === at)
        .filter((name) => !exact(name) && !(parts(name).size === 1 && parts(name).has(code)));
    if (kept.length) { lines.push(`  ${JSON.stringify(code)}: ${JSON.stringify(kept).replaceAll('","', '", "')}`); }
}
// /Localization/Cultures drops a culture whose name an earlier one has, so the demo learns its codes here.
const shown = rows.filter((p, at) => rows.findIndex((q) => same(q[3], p[3])) === at);
const listed = (name) => shown.some((p) => [p[3], p[0], p[1], p[2]].some((field) => field && same(field, name)));
for (const [t, b, tag] of rows.filter((p) => !shown.includes(p))) {
    const hidden = [t, b, tag].filter((code) => code && !listed(code));
    if (hidden.length) { lines.push(`  ${JSON.stringify(tag.includes('-') ? tag : t)}: ${JSON.stringify(hidden)}`); }
}
// OpenSubtitles and the tools that load from it call Brazilian Portuguese pob.
lines.push('  "pt-br": ["pob"]');
lines.sort();
writeFileSync(`${project}/LanguageNames.json`, '{\n' + lines.join(',\n') + '\n}\n');
console.log(`Jellyfin ${major}.${minor}, node ${process.versions.node}, icu ${process.versions.icu}, cldr ${process.versions.cldr}, ${lines.length} languages`);
