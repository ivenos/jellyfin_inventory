#!/bin/sh
# Rebuilds the README animation from the sample library of the demo, so a change to the page can be shown
# without arranging one by hand.
set -eu

ROOT=$(CDPATH='' cd -- "$(dirname -- "$0")/../.." && pwd)
# The tags latest and noble have stood still since August 2024.
BROWSER_IMAGE="${PLAYWRIGHT_IMAGE:-mcr.microsoft.com/playwright:v$(curl -fsS https://registry.npmjs.org/-/package/playwright/dist-tags | sed -n 's/.*"latest":"\([0-9.]*\)".*/\1/p')-noble}"
# The image carries the browsers but not the library, and the two have to be the same release.
BROWSER_VERSION=$(printf '%s' "$BROWSER_IMAGE" | sed -n 's/.*:v\([0-9.]*\).*/\1/p')
: "${BROWSER_VERSION:?no Playwright version in $BROWSER_IMAGE}"
trap 'docker rm -f "${CONTAINER:-}" >/dev/null 2>&1 || true' EXIT
trap 'exit 130' INT TERM
PORT="${PORT:-8093}"
CONTAINER="jellyfin_inventory-screenshots-$PORT"
INVENTORY_DEMO_DIR="$HOME/.cache/jellyfin_inventory-screenshots-$PORT"
# A film in several versions gives the movies tab a second level, and with it the bar to expand to them.
set -- "$@" --no-versions
. "$ROOT/demo/serve.sh"

echo "== recording =="
rm -rf "$WORK/frames"
mkdir -p "$WORK/browser" "$WORK/frames"
cat >"$WORK/browser/shots.mjs" <<'SHOTS'
import { readFileSync, writeFileSync } from 'node:fs';
import { chromium } from 'playwright';

const BASE = 'http://localhost:8096';
const browser = await chromium.launch({ args: ['--no-sandbox'] });
// Wide enough for the toolbar on one line and small enough to read at the width of a README.
// The height ends Jellyfin's sidebar between two entries.
const screen = { viewport: { width: 1440, height: 795 }, deviceScaleFactor: 4 / 3, locale: 'en-US' };
const page = await browser.newPage(screen);

await page.goto(BASE + '/web/index.html#/login', { waitUntil: 'domcontentloaded' });
await page.waitForSelector('input#txtManualName', { timeout: 60000 });
await page.fill('input#txtManualName', 'admin');
await page.fill('input#txtManualPassword', 'inventoryshots');
await page.locator('button:visible').first().click();
await page.waitForTimeout(6000);

// Jellyfin serves the embedded page from a cache a restart does not clear.
await page.evaluate(() => fetch('/web/ConfigurationPage?name=Inventory&cb=' + Date.now()));
await page.goto(BASE + '/web/index.html#/configurationpage?name=Inventory', { waitUntil: 'domcontentloaded' });
await page.waitForSelector('#invBody tr', { timeout: 60000 });
await page.click('.invType[data-type="Movie"]');
await page.waitForSelector('.invType[data-type="Movie"][aria-pressed="true"]:not([aria-busy])', { timeout: 30000 });
await page.waitForTimeout(1500);

if (await page.evaluate(() => document.querySelector('.invTools').getBoundingClientRect().top
    >= document.querySelector('.invTypes').getBoundingClientRect().bottom)) {
    console.log(`WARNING: the toolbar wraps at ${screen.viewport.width} px, the animation needs a wider window`);
}

const look = (view, at) => view.evaluate((at) => {
    const place = (node) => [node.getBoundingClientRect().x, node.getBoundingClientRect().y];
    const drawer = document.querySelector(at.drawer);
    const read = (selector) => [...drawer.querySelectorAll(selector)]
        .map((node) => [node.textContent.trim(), ...place(node), getComputedStyle(node).fontSize]);
    return {
        menu: read(at.entry),
        sections: read(at.section),
        drawer: [drawer.getBoundingClientRect().width, getComputedStyle(drawer).backgroundColor],
        selected: [getComputedStyle(drawer.querySelector(at.selected)).backgroundColor],
        bar: [document.querySelector(at.bar).getBoundingClientRect().height],
        page: place(document.querySelector(at.page)),
    };
}, at);
const same = (a, b) => typeof a === 'number' ? Math.abs(a - b) <= 1
    : Array.isArray(a) ? a.length === b.length && a.every((value, at) => same(value, b[at])) : a === b;

const shell = await browser.newPage(screen);
await shell.route('http://demo.invalid/**', (route) => {
    const file = '/repo/demo/web' + new URL(route.request().url()).pathname;
    return file.endsWith('/index.html')
        ? route.fulfill({ contentType: 'text/html', body: readFileSync(file, 'utf8')
            .replace('src="demo.js">', '>import { drawShell } from "./shell.js"; drawShell({ Version: "" });') })
        : route.fulfill({ path: file });
});
await shell.goto('http://demo.invalid/index.html');
await shell.waitForSelector('#demoDrawer li');

try {
    const theirs = await look(page, { drawer: '.MuiDrawer-paper', entry: 'span.MuiListItemText-primary',
        section: '.MuiListSubheader-root', selected: '.Mui-selected', bar: 'header', page: '#InventoryPage' });
    const ours = await look(shell, { drawer: '#demoDrawer', entry: 'li span',
        section: 'h3', selected: '[aria-current]', bar: '.demoBar', page: '#demoView' });
    for (const part of Object.keys(theirs).filter((part) => !same(theirs[part], ours[part]))) {
        console.log(`WARNING: the dashboard of the demo differs from Jellyfin's in its ${part}`);
        console.log(`  Jellyfin: ${JSON.stringify(theirs[part])}\n  demo:     ${JSON.stringify(ours[part])}`);
    }
} catch (error) {
    console.log(`WARNING: the dashboard of the demo could not be held against Jellyfin's: ${error.message}`);
}
await shell.close();

// A screenshot leaves out the mouse pointer, so one is drawn where the mouse is.
await page.evaluate(() => {
    const pointer = document.createElement('div');
    pointer.id = 'shotPointer';
    pointer.innerHTML = '<svg viewBox="0 0 16 24" width="22" height="33"><path d="M1 1v19l5-5 3.5 7.5 3-1.4L9 13.7h7z" fill="#fff" stroke="#111" stroke-width="1.2" stroke-linejoin="round"/></svg>';
    const ring = document.createElement('div');
    ring.id = 'shotRing';
    const style = document.createElement('style');
    style.textContent = `
        #shotPointer, #shotRing { position: fixed; left: 0; top: 0; pointer-events: none; z-index: 2147483647; }
        #shotPointer svg { display: block; filter: drop-shadow(0 1px 2px rgba(0,0,0,.6)); }
        #shotRing { width: 36px; height: 36px; margin: -18px 0 0 -18px; border-radius: 50%;
            border: 2px solid rgba(255,255,255,.9); opacity: 0; }`;
    document.head.appendChild(style);
    document.body.append(ring, pointer);
});

const frames = [];
let at = { x: screen.viewport.width * 0.62, y: screen.viewport.height * 0.55 };

const shot = async (ms) => {
    const file = `${String(frames.length).padStart(4, '0')}.png`;
    await page.screenshot({ path: `/frames/${file}` });
    frames.push(`${ms} ${file}`);
};

const place = async ({ x, y }) => {
    await page.evaluate(({ x, y }) => {
        document.getElementById('shotPointer').style.transform = `translate(${x - 1}px, ${y - 1}px)`;
    }, { x, y });
    await page.mouse.move(x, y);
};

const moveTo = async (selector) => {
    const box = await page.locator(selector).first().boundingBox();
    if (!box) { throw new Error(`nothing to point at: ${selector}`); }
    const from = at;
    const to = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
    for (let step = 1; step <= 9; step++) {
        const t = step / 9;
        const ease = t < 0.5 ? 2 * t * t : 1 - Math.pow(2 - 2 * t, 2) / 2;
        await place({ x: from.x + (to.x - from.x) * ease, y: from.y + (to.y - from.y) * ease });
        await shot(step === 9 ? 180 : 33);
    }
    at = to;
};

const ring = async () => {
    for (const [scale, opacity] of [[0.4, 0.9], [0.75, 0.6], [1.1, 0.25]]) {
        await page.evaluate(({ x, y, scale, opacity }) => {
            const ring = document.getElementById('shotRing');
            ring.style.transform = `translate(${x}px, ${y}px) scale(${scale})`;
            ring.style.opacity = opacity;
        }, { ...at, scale, opacity });
        await shot(40);
    }
    await page.evaluate(() => { document.getElementById('shotRing').style.opacity = 0; });
};

const loaded = () => page.waitForResponse((response) => response.url().includes('/Inventory/Items'), { timeout: 60000 });

const settle = async () => {
    await page.waitForFunction(() => !document.querySelector('#InventoryPage [aria-busy="true"], #InventoryPage .invTwisty[data-busy]'),
        null, { timeout: 60000 });
    await page.waitForTimeout(400);
};

const click = async (selector, { load = false } = {}) => {
    await moveTo(selector);
    const answer = load ? loaded() : null;
    await page.mouse.down();
    await ring();
    await page.mouse.up();
    await answer;
    await settle();
};

// The list of a select opens outside the page, where a screenshot doesn't reach.
const choose = async (selector, value, { load = true } = {}) => {
    await moveTo(selector);
    await ring();
    const answer = load ? loaded() : null;
    await page.locator(selector).first().selectOption(value);
    await answer;
    await settle();
};

const type = async (selector, text) => {
    await click(selector);
    const answer = loaded();
    for (const letter of text) {
        await page.keyboard.type(letter);
        await shot(120);
    }
    await answer;
    await settle();
};

await place(at);
await shot(2200);

await click('#invHead th:has-text("Size"):not(:has-text("/"))', { load: true });
await shot(2000);

await click('#invFilterBtn');
await shot(500);
const filter = '#invFilters .invFilter:last-child';
await choose(`${filter} select >> nth=0`, 'videoCodec', { load: false });
await shot(400);
await choose(`${filter} .invOp select`, 'eq', { load: false });
await shot(400);
await type(`${filter} input`, 'av1');
await shot(2800);

await click(`${filter} .invDrop`, { load: true });
await click('#invFilterBtn');
await shot(300);

await click('.invType[data-type="Series"]', { load: true });
await shot(1200);
await choose('#invExpand', '1');
await shot(1300);
await choose('#invExpand', '2');
await shot(2000);

await click('#invPickBtn');
await shot(500);
for (const row of [3, 4, 5]) {
    await click(`#invBody tr:nth-child(${row}) .invPick input`);
    await shot(250);
}
await click('#invAddTo');
await shot(2200);
await click('#invDialogCancel');
await shot(300);

await click('#invExportBtn');
await shot(2200);

writeFileSync('/frames/frames.txt', frames.join('\n') + '\n');
console.log(`${frames.length} frames`);
await browser.close();
SHOTS

docker run --rm --init --security-opt label=disable --network "container:$CONTAINER" --ipc=host \
    -e DEBIAN_FRONTEND=noninteractive -e DEBCONF_NOWARNINGS=yes -e USER_ID="$(id -u)" -e GROUP_ID="$(id -g)" \
    -e BROWSER_VERSION="$BROWSER_VERSION" \
    -v "$WORK/browser:/b" -v "$WORK/frames:/frames" -v "$ROOT/.github/assets:/out" -v "$ROOT:/repo:ro" -w /b \
    "$BROWSER_IMAGE" sh -c '
set -e
apt-get update -qq >/dev/null
apt-get install -qq -y --no-install-recommends libavif-bin >/dev/null
as_user() { setpriv --reuid="$USER_ID" --regid="$GROUP_ID" --clear-groups env HOME=/tmp "$@"; }
[ -f "node_modules/.playwright-$BROWSER_VERSION" ] || {
    rm -rf node_modules
    as_user npm install --no-audit --no-fund --loglevel=error "playwright@$BROWSER_VERSION"
    as_user touch "node_modules/.playwright-$BROWSER_VERSION"
}
as_user node /b/shots.mjs
set --
while read -r ms file; do set -- "$@" --duration "$ms" "/frames/$file"; done </frames/frames.txt
echo "encoding the animation, this takes a few minutes"
as_user avifenc -j all --timescale 1000 -q 80 -s 0 -d 10 -y 444 --cicp 1/13/6 --ignore-exif --ignore-xmp "$@" /out/inventory.avif >/dev/null'

ls -l "$ROOT/.github/assets/inventory.avif"
