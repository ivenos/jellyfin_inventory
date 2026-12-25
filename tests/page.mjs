import { readFileSync } from 'node:fs';
import { JSDOM, VirtualConsole } from 'jsdom';

const [html, schemaFile, ...itemFiles] = process.argv.slice(2);
const schema = JSON.parse(readFileSync(schemaFile, 'utf8'));
const source = readFileSync(html, 'utf8');
const read = (file) => JSON.parse(readFileSync(file, 'utf8'));
const everywhere = { column: 'name', op: 'contains', value: 'a' };
const videoOnly = { column: 'videoCodec', op: 'contains', value: 'hevc' };
const bookmark = (type, filters) => '#/configurationpage?name=Inventory&mediaType=' + type + '&filters=' + encodeURIComponent(JSON.stringify(filters));
const links = {
    kept: '#/configurationpage?name=Inventory&mediaType=Movie&search=Blue',
    elsewhere: bookmark('MusicAlbum', [everywhere, videoOnly]),
    typing: '#/configurationpage?name=Inventory&mediaType=Movie&search=Night&sortBy=size&descending=true',
    capped: bookmark('Movie', Array.from({ length: schema.MaxFilters + 1 }, (_, n) => ({ column: 'name', op: 'contains', value: 'a' + n }))),
};

function gate() {
    let open;
    const held = new Promise((resolve) => { open = resolve; });
    return { held: held, open: open };
}

async function render(items, mode) {
    let overlay = 0;
    let served = 0;
    let downloads = 0;
    const saved = [];
    let failing = false;
    let resized = false;
    let shrunk = false;
    const schemaGates = [gate(), gate()];
    const held = gate();
    const rows = gate();
    let hold = false;
    const late = gate();
    const music = gate();
    // A tab with a level under it, so its rows carry a control that opens them.
    const openable = JSON.parse(JSON.stringify(items));
    openable.Rows.forEach(function (row) { row.Expandable = true; });
    const deep = JSON.parse(JSON.stringify(schema));
    deep.MediaTypes[0].Levels = [deep.MediaTypes[0].Levels[0], { Level: 'Child', Label: 'Children' }];
    deep.MediaTypes[0].ExpandedTo = null;
    deep.MaxFilters = 2;
    const download = gate();
    const asked = [];
    const listening = [];
    const fetched = [];
    const credentials = [];
    const posted = [];
    const versioned = JSON.parse(JSON.stringify(schema));
    versioned.MediaTypes[0].Levels = [{ Level: 'Movie', Label: 'Movies' }, { Level: 'Version', Label: 'Versions' }];
    versioned.MediaTypes[0].ExpandedTo = null;
    const narrowed = JSON.parse(JSON.stringify(schema));
    narrowed.Columns = narrowed.Columns.filter((column) => column.Key !== 'videoCodec');
    // The second visit finds a library that has changed, so a discarded answer is visible.
    const changed = JSON.parse(JSON.stringify(schema));
    changed.MediaTypes.forEach(function (type) { type.Label = 'New ' + type.Label; });
    const picking = ['toolbar', 'pick', 'scope', 'remove', 'late', 'pages', 'overcount', 'nested', 'elsewhere', 'mingled', 'markup', 'cuts', 'dialog'].includes(mode);
    const toasts = [];
    const targets = {
        Collections: [{ Id: 'c1', Name: 'Classics' }, { Id: 'c2', Name: 'Rainy, Weekend' }],
        Playlists: mode === 'remove' ? null : [{ Id: 'p1', Name: 'Road trip' }],
    };
    const answer = { Count: 5, Skipped: 1, fail: false };
    // A page of the size asked for, so the table has more matches than rows.
    const paged = (url, from) => {
        const query = new URLSearchParams(url.split('?')[1]);
        const start = Number(query.get('startIndex')) || 0;
        return { ...from, Rows: from.Rows.slice(start, start + Number(query.get('limit') || 100)) };
    };
    // A gate set here holds that kind of answer until the run opens it.
    const slow = { items: null, children: null, listed: null, targets: null, posted: null, columns: null };
    const languages = { toolbar: 'mr', digits: 'ar', lakh: 'hi-IN' };
    const crowd = { ...openable, TotalCount: 120, TotalItems: 120, Rows: Array.from({ length: 120 }, (_, n) => ({ ...openable.Rows[0], Id: 'row' + n })) };
    const dated = { ...items, Columns: [{ Key: 'dateAdded', Label: 'Date added', Format: 'Date' }], Rows: [{ Id: 'day', Values: { name: 'Day', dateAdded: '2024-03-01T23:30:00.0000000Z' } }] };
    const markup = '<img src="x" alt="y"> & Co';
    if (mode === 'markup') { targets.Collections[0].Name = markup; }
    const marked = { ...openable, Columns: [...openable.Columns].reverse(), Rows: openable.Rows.map((row) => ({ ...row, Values: { ...row.Values, name: markup } })) };
    const after = (kind, value) => (slow[kind] ? slow[kind].held.then(() => value) : Promise.resolve(value));

    const dom = new JSDOM(source, {
        runScripts: 'dangerously',
        url: 'http://localhost/web/index.html' + (links[mode] ?? (mode === 'address' || mode === 'views' ? '#/configurationpage?name=Inventory' : '')),
        virtualConsole: new VirtualConsole()
            .on('jsdomError', (e) => { if (!e.message.startsWith('Not implemented')) { process.exitCode = 1; console.error(`${mode}: ${e.message}`); } }),
        beforeParse(window) {
            [window, window.document].forEach(function (target) {
                const add = target.addEventListener.bind(target);
                target.addEventListener = (type, listener, options) => {
                    listening.push(options && options.signal);
                    return add(type, listener, options);
                };
            });
            window.ApiClient = {
                serverId: () => 'server',
                accessToken: () => 'token',
                getCurrentUserId: () => 'user',
                getUrl: (path, params) => path + '?' + new window.URLSearchParams(params || {}),
                getJSON: (url) => {
                    asked.push(url);
                    if (url.startsWith('Inventory/Schema')) {
                        if (mode === 'down' || (mode === 'offline' && failing === true)) { return Promise.reject(new Error('no')); }
                        if (mode === 'stuck' || mode === 'filter' || ['tree', 'nested', 'mingled', 'crowd', 'markup', 'undone'].includes(mode)) { return Promise.resolve(deep); }
                        if (mode === 'vacant') { return Promise.resolve({ ...schema, MediaTypes: [] }); }
                        if (mode === 'typing') { return schemaGates[0].held.then(() => schema); }
                        if (mode === 'files' || mode === 'cuts') { return Promise.resolve(versioned); }
                        if (mode === 'offline' && resized) { return Promise.resolve({ ...schema, PageSize: 3 }); }
                        const call = ++served;
                        if (mode === 'gone') { return Promise.resolve(call > 1 ? narrowed : schema); }
                        if (mode === 'stale') {
                            return call > 1 ? schemaGates[1].held.then(() => changed) : Promise.resolve(schema);
                        }
                        if (mode === 'overlay') {
                            return schemaGates[call - 1].held.then(() => (call > 1 ? changed : schema));
                        }
                        return Promise.resolve(schema);
                    }

                    if (url.startsWith('Inventory/Items')) {
                        if (mode === 'failed' || (failing && (mode !== 'undone' || url.includes('parentIds=') === (failing === 'below')))) {
                            return (slow.items ? slow.items.held : Promise.resolve()).then(() => { throw new Error('no'); });
                        }
                        if (mode === 'columns' && url.includes('mediaType=MusicAlbum')) {
                            return music.held.then(() => ({ ...items, Columns: schema.Columns.filter((column) => ['name', 'subtitleTracks'].includes(column.Key)) }));
                        }
                        if (mode === 'stuck' && url.includes('parentIds=')) {
                            return held.held.then(() => items);
                        }

                        if (['tree', 'nested', 'mingled', 'crowd', 'undone'].includes(mode) && url.includes('parentIds=')) {
                            const ids = new window.URLSearchParams(url.split('?')[1]).get('parentIds').split(',');
                            return after('children', { ...items, Rows: ids.flatMap((id) => [1, 2].map((n) => (
                                { Id: id + '-' + n, ParentId: id, Expandable: false, Values: { name: 'child ' + n } }))) });
                        }

                        // The version an item plays by default goes by the item's id.
                        if (mode === 'cuts' && url.includes('parentIds=')) {
                            const ids = new window.URLSearchParams(url.split('?')[1]).get('parentIds').split(',');
                            return Promise.resolve({ ...items, Rows: ids.flatMap((id) => [id, id + '-2'].map((version) => (
                                { Id: version, ParentId: id, VersionOf: id, Expandable: false, Values: { name: 'cut' } }))) });
                        }

                        if (mode === 'cuts' && url.includes('search=cut')) {
                            const [film, other] = items.Rows;
                            const versions = [film.Id, film.Id + '-2'].map((id) => ({ ...film, Id: id, ParentId: film.Id, VersionOf: film.Id }));
                            return Promise.resolve(paged(url, { ...items, TotalCount: 4, TotalItems: 2, Rows: [film, ...versions, other] }));
                        }

                        if (mode === 'offline' && url.includes('search=nothing')) { return Promise.resolve({ ...items, TotalCount: 0, TotalItems: 0, Rows: [] }); }
                        if (mode === 'offline') { return Promise.resolve(paged(url, items)); }
                        if (mode === 'stuck' || mode === 'filter' || mode === 'tree') { return Promise.resolve(openable); }
                        if (mode === 'undone') { return Promise.resolve({ ...openable, Rows: openable.Rows.slice(0, 2) }); }
                        if (mode === 'crowd') { return Promise.resolve(crowd); }
                        if (mode === 'dates') { return Promise.resolve(dated); }
                        if (mode === 'markup') { return Promise.resolve(marked); }
                        // Lists the children of the first row once a filter asks for their level.
                        if (mode === 'mingled' && url.includes('level=Child')) {
                            return Promise.resolve(paged(url, { ...items, TotalCount: 4, TotalItems: 4, Rows: [1, 2, 3, 4].map((n) => (
                                { Id: items.Rows[0].Id + '-' + n, Expandable: false, Values: { name: 'child ' + n } })) }));
                        }
                        if (mode === 'within') { return Promise.resolve({ ...items, Rows: items.Rows.map((row, at) => (at ? row : { ...row, Within: 'Shelf' })) }); }
                        if (mode === 'scope' && url.includes('search=Night')) { return after('items', paged(url, { ...items, TotalCount: 4, TotalItems: 4, Rows: items.Rows.slice(3) })); }
                        if (picking) { return after('items', paged(url, ['nested', 'mingled', 'cuts'].includes(mode) ? openable : items)); }
                        if (shrunk) {
                            const kept = /startIndex=0\b/.test(url) ? items.Rows.slice(0, 2) : [];
                            return Promise.resolve({ ...items, Rows: kept, TotalCount: 2 });
                        }
                        if (hold) {
                            hold = false;
                            return late.held.then(() => ({ ...items, Rows: items.Rows.slice(0, 1), TotalCount: 1 }));
                        }

                        // Held so the busy state can be read while the rows are still on their way.
                        return mode === 'stale' || mode === 'overlay'
                            ? Promise.resolve(items)
                            : rows.held.then(() => items);
                    }

                    if (url.startsWith('Inventory/Targets') && picking) { return after('targets', JSON.parse(JSON.stringify(targets))); }
                    return Promise.reject(new Error('unexpected ' + url));
                },
                ajax: (options) => {
                    if (options.url.startsWith('Inventory/Targets/Listed')) {
                        const { Ids, All } = JSON.parse(options.data);
                        const listed = (All.Search === 'Night' ? items.Rows.slice(3) : items.Rows).map((row) => row.Id);
                        if (answer.unlisted) { return Promise.reject(new Error('no')); }
                        return after('listed', Ids.filter((id) => (All.Level === 'Child' ? id.startsWith(listed[0] + '-') : listed.includes(id))));
                    }
                    posted.push(options);
                    if (!options.url.startsWith('Inventory/Targets')) { return after('columns', {}); }
                    const body = JSON.parse(options.data);
                    if (options.url.startsWith('Inventory/Targets/Held')) {
                        // Only the server knows where an all-selection is, so one is taken to be in the first collection and every playlist.
                        const holds = !!body.All || body.Ids.includes(items.Rows[0].Id);
                        return after('targets', {
                            Collections: holds ? [targets.Collections[0]] : [],
                            Playlists: targets.Playlists && (holds ? targets.Playlists : []),
                        });
                    }
                    if (answer.fail) { return after('posted').then(() => { throw answer.fail === true ? new Error('no') : answer.fail; }); }
                    const known = targets.Collections.concat(targets.Playlists || []).filter((target) => target.Id === body.Id)[0];
                    return after('posted', { Id: body.Id || 'n1', Name: known ? known.Name : body.Name, Count: answer.Count, Skipped: answer.Skipped });
                },
            };
            window.Dashboard = {
                showLoadingMsg() { overlay++; },
                hideLoadingMsg() { overlay = 0; },
                alert(message) {
                    toasts.push(message);
                    if (!picking && !['failed', 'retry', 'stuck', 'switch', 'down', 'offline', 'views', 'refused', 'undone', 'kept'].includes(mode)) {
                        throw new Error('the page gave up: ' + message);
                    }
                },
            };
            // jsdom has the element but neither of its methods.
            window.HTMLDialogElement.prototype.showModal = function () { this.setAttribute('open', ''); };
            window.HTMLDialogElement.prototype.close = function () { this.removeAttribute('open'); };
            window.URL.createObjectURL = () => 'blob:export';
            window.URL.revokeObjectURL = () => {};
            window.HTMLAnchorElement.prototype.click = function () { saved.push(this.download); };
            // The first export of a hung run never lands, the way a half open connection behaves.
            window.fetch = (target, options) => (fetched.push(target), credentials.push(options.headers.Authorization), mode === 'hung' && ++downloads === 1
                ? new Promise(() => {})
                : download.held.then(() => ({
                    ok: mode !== 'refused',
                    status: mode === 'refused' ? 500 : 200,
                    headers: { get: (name) => (name === 'Content-Disposition' ? 'attachment; filename=inventory-sent.csv' : null) },
                    blob: () => Promise.resolve('bytes'),
                })));
        },
    });

    const { window } = dom;
    const page = window.document.querySelector('#InventoryPage');
    const settle = async () => {
        for (let i = 0; i < 20; i++) { await new Promise((done) => window.setTimeout(done, 0)); }
    };
    const spinning = () => page.querySelectorAll('.invType.invLoad, .invBusy').length;
    const show = () => page.dispatchEvent(new window.Event('pageshow'));
    const leave = () => page.dispatchEvent(new window.Event('viewhide'));
    const click = (selector) => page.querySelector(selector)
        .dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
    const all = (selector) => [...page.querySelectorAll(selector)].map((n) => n.textContent.trim());
    const buttons = () => [page.querySelector('#invCsv'), page.querySelector('#invOds')];
    const disabled = () => buttons().map((b) => b.disabled).join(',');
    const requests = () => asked.filter((url) => url.startsWith('Inventory/Items'));
    const param = (url, key) => new URL(url, 'http://localhost/').searchParams.get(key);
    const change = (node, value, event) => {
        node.value = value;
        node.dispatchEvent(new window.Event(event, { bubbles: true }));
    };
    const typed = () => new Promise((done) => window.setTimeout(done, 400));
    // The web client keeps the view it left, and a second address for this page adds another.
    const another = () => {
        const copy = new window.DOMParser().parseFromString(source, 'text/html').querySelector('#InventoryPage');
        const code = copy.querySelector('script').textContent;
        // Taken out before the copy is inserted, since jsdom runs a script that arrives with it.
        copy.querySelector('script').remove();
        const second = window.document.importNode(copy, true);
        window.document.body.appendChild(second);
        const script = window.document.createElement('script');
        script.textContent = code;
        window.document.body.appendChild(script);
        return second;
    };

    if (mode === 'rtl') { window.document.documentElement.setAttribute('dir', 'rtl'); }
    // Marathi has digits of its own and no strings of the plugin's.
    if (languages[mode]) { window.document.documentElement.setAttribute('lang', languages[mode]); }
    show();
    await settle();
    const waiting = spinning();

    if (mode === 'within') {
        const rows = [...page.querySelectorAll('#invBody tr')].map((tr) => tr.querySelector('a[href^="#/details"]').closest('td'));
        const name = items.Rows[0].Values.name;
        const report = { shown: [rows[0].textContent.trim() === 'Shelf · ' + name, rows[0].querySelector('a').textContent === name,
            rows.slice(1).every((td) => !td.querySelector('.invWithin'))].join('/') };
        window.close();
        return report;
    }

    if (mode === 'stale') {
        show();
        await settle();
        // A tab is clickable while the schema of this visit is still on its way.
        page.querySelectorAll('.invType')[1].dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        schemaGates[1].open();
        await settle();
        const report = { overlay: overlay, tabs: all('.invType').join(',') };
        window.close();
        return report;
    }

    if (mode === 'dates') {
        const shown = [];
        window.document.documentElement.setAttribute('lang', 'de');
        for (const chosen of [null, 'en_GB', '', 'no locale']) {
            if (chosen !== null) { window.localStorage.setItem('user-datetimelocale', chosen); }
            leave();
            show();
            await settle();
            shown.push(all('#invBody td')[0]);
        }
        click('#invPickBtn');
        const label = page.querySelector('#invBody td.invPick input').getAttribute('aria-label');
        window.close();
        return { shown: shown.join('|'), label: label };
    }

    if (mode === 'typing') {
        change(page.querySelector('#invSearch'), 'Blue ', 'input');
        const offered = () => ['#invColumnsBtn', '#invFilterBtn', '#invPickBtn', '#invExportBtn'].map((id) => !page.querySelector(id).disabled).join();
        const early = offered();
        schemaGates[0].open();
        rows.open();
        await typed();
        await settle();
        const report = { kept: [page.querySelector('#invSearch').value, requests().map((url) => param(url, 'search') + ':' + param(url, 'sortBy')).join(',')].join('/'),
            offered: early + '/' + offered() };
        window.close();
        return report;
    }

    if (mode === 'overlay') {
        leave();
        await settle();
        show();
        await settle();
        // The answer to the visit that was left arrives while this one is still waiting.
        schemaGates[0].open();
        await settle();
        const stolen = overlay;
        const inert = () => window.document.querySelector('#invFilterPanel').inert;
        const locked = inert();
        schemaGates[1].open();
        await settle();
        const report = { locked: locked + '/' + inert(), pending: stolen, settled: overlay, tabs: all('.invType').join(',') };
        window.close();
        return report;
    }

    if (mode === 'hide') {
        // Left while the rows are still on their way, which is when a spinner gets stranded.
        leave();
        await settle();
        const stranded = spinning();
        rows.open();
        await settle();
        window.close();
        return { busy: waiting, stranded: stranded };
    }

    rows.open();
    await settle();

    if (mode === 'failed' || mode === 'down' || mode === 'vacant') {
        const report = {
            message: page.querySelector('#invEmpty').textContent.trim(),
            shown: page.querySelector('#invEmpty').style.display !== 'none',
            columns: page.querySelector('#invColumnsBtn').disabled,
            dead: ['#invColumnsBtn', '#invFilterBtn', '#invCsv', '#invOds', '#invPrev', '#invNext']
                .map((id) => page.querySelector(id).disabled).join(','),
        };
        window.close();
        return report;
    }

    if (mode === 'offline') {
        const back = async (fails) => {
            leave();
            await settle();
            failing = fails;
            show();
            await settle();
        };
        await back(true);
        const report = {
            filters: page.querySelector('#invFilterBtn').disabled,
            select: page.querySelector('#invPickBtn').disabled,
            locked: page.querySelector('#invFilterPanel').inert,
            overlay: overlay,
            rows: page.querySelectorAll('#invBody tr').length,
        };
        failing = false;
        // Left before the answer.
        click('#invNext');
        const first = param(requests().at(-1), 'startIndex');
        await back(true);
        failing = false;
        click('#invNext');
        await settle();
        report.turned = first + '/' + param(requests().at(-1), 'startIndex');
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await back(false);
        report.typed = param(requests().at(-1), 'search') + '/' + param(requests().at(-1), 'startIndex');
        const sort = () => page.querySelector('#invHead th[data-key="name"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        sort();
        await settle();
        const order = param(requests().at(-1), 'descending');
        failing = true;
        sort();
        await settle();
        failing = false;
        click('#invNext');
        await settle();
        report.sorted = String(param(requests().at(-1), 'descending') === order);
        click('#invPickBtn');
        page.querySelector('#invPickPage').click();
        const offered = () => page.querySelector('#invPickAll').style.display === '';
        const before = offered();
        failing = true;
        slow.items = gate();
        for (const text of ['Red', 'Blue']) {
            change(page.querySelector('#invSearch'), text, 'input');
            await typed();
        }
        slow.items.open();
        await settle();
        slow.items = null;
        report.picks = before + '/' + offered();
        // The view answers, and the rows don't.
        await back('rows');
        failing = false;
        click('#invNext');
        await settle();
        report.next = param(requests().at(-1), 'startIndex');
        resized = true;
        await back(false);
        resized = false;
        report.resized = param(requests().at(-1), 'startIndex') + '/' + param(requests().at(-1), 'limit');
        const empty = () => page.querySelector('#invEmpty').style.display === '' && page.querySelector('#invEmpty').textContent;
        change(page.querySelector('#invSearch'), 'nothing', 'input');
        await typed();
        await settle();
        const none = empty();
        await back(true);
        report.nothing = String(none !== false && empty() === none);
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await back(false);
        // Typed right before leaving, so the table on screen answers the search before.
        change(page.querySelector('#invSearch'), 'Red', 'input');
        await back(true);
        report.outdated = page.querySelectorAll('#invBody tr').length + '/' + (empty() !== false && empty() !== none);
        failing = true;
        page.querySelectorAll('.invType')[1].click();
        await settle();
        await back(true);
        report.blank = String(page.querySelector('#invEmpty').style.display === '' && page.querySelector('#invEmpty').textContent !== '');
        window.close();
        return report;
    }

    if (mode === 'kept') {
        const report = {};
        for (const [name, fails] of [['fine', false], ['rows', 'rows']]) {
            failing = false;
            change(page.querySelector('#invSearch'), 'Night', 'input');
            await typed();
            await settle();
            leave();
            window.location.hash = '#/dashboard';
            await settle();
            failing = fails;
            toasts.length = 0;
            const before = requests().length;
            window.location.hash = links.kept;
            show();
            await settle();
            report[name] = [requests().length - before, param(requests().at(-1), 'search'), toasts.length].join('/');
        }
        window.close();
        return report;
    }

    if (mode === 'scroll') {
        const scroller = page.querySelector('.invScroll');
        scroller.scrollTop = 300;
        scroller.scrollLeft = 200;
        click('#invColumnsBtn');
        const year = page.querySelector('#invGroups input[data-key="year"]');
        year.checked = true;
        year.dispatchEvent(new window.Event('change', { bubbles: true }));
        await settle();
        const kept = scroller.scrollTop;
        click('#invNext');
        await settle();
        const report = { kept: kept, turned: scroller.scrollTop, sideways: String(scroller.scrollLeft) };
        page.querySelectorAll('.invType')[1].click();
        await settle();
        report.sideways += '/' + scroller.scrollLeft;
        window.close();
        return report;
    }

    if (mode === 'hung') {
        click('#invCsv');
        await settle();
        const during = disabled();
        // Left with the download still open, then asked for the other format on the way back.
        leave();
        await settle();
        show();
        await settle();
        click('#invOds');
        await settle();
        download.open();
        await settle();
        const report = { during: during, after: disabled(), spinning: spinning() };
        window.close();
        return report;
    }

    if (mode === 'retry') {
        failing = true;
        click('#invNext');
        await settle();
        const stale = page.querySelector('#invPage').textContent.trim();
        const blank = page.querySelector('#invEmpty').style.display !== 'none';
        failing = false;
        click('#invNext');
        await settle();
        const turned = requests().pop().match(/startIndex=\d+/)[0];
        failing = true;
        page.querySelector('#invHead th').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        failing = false;
        click('#invNext');
        await settle();
        const sorted = requests().pop().match(/sortBy=[^&]*&descending=\w+&startIndex=\d+/)[0];
        leave();
        await settle();
        failing = true;
        show();
        await settle();
        failing = false;
        const before = requests().length;
        click('#invNext');
        await settle();
        const report = { pager: stale, blank: blank, asked: turned, sorted: sorted, revisit: requests().length - before };
        window.close();
        return report;
    }

    if (mode === 'beyond') {
        // Two of the seven rows are left by the time the next page is asked for.
        shrunk = true;
        const before = asked.length;
        click('#invNext');
        await settle();
        const report = {
            asked: asked.slice(before).map((url) => url.match(/startIndex=(\d+)/)[1]).join(','),
            rows: page.querySelectorAll('#invBody tr').length,
            pager: page.querySelector('#invPage').textContent.trim(),
        };
        window.close();
        return report;
    }

    if (mode === 'switch') {
        failing = true;
        page.querySelectorAll('.invType')[1].dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        const report = {
            selected: all('.invType.selected').join(','),
            rows: page.querySelectorAll('#invBody tr').length,
            headers: page.querySelectorAll('#invHead th').length,
            totals: page.querySelector('#invTotals').textContent.trim(),
            columns: page.querySelector('#invColumnsBtn').disabled,
            select: page.querySelector('#invPickBtn').disabled,
            boxes: page.querySelectorAll('#invGroups input').length,
            pager: [page.querySelector('#invPage').textContent, page.querySelector('#invPrev').disabled,
                page.querySelector('#invNext').disabled].join('/'),
        };
        window.close();
        return report;
    }

    if (mode === 'columns') {
        const watched = ['series', 'artists', 'authors', 'duplicates', 'videoCodec', 'interlaced', 'height', 'audioCodec', 'subtitleTracks'];
        const among = (keys) => watched.filter((key) => keys.includes(key)).join(',');
        const offered = () => among([...page.querySelectorAll('#invGroups input')].map((input) => input.getAttribute('data-key')));
        const column = () => page.querySelector('#invFilters select');
        const filterable = () => among([...column().options].map((option) => option.value));
        const tab = async (type) => {
            page.querySelector(`.invType[data-type="${type}"]`).dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
            await settle();
        };
        click('#invFilterBtn');
        await settle();
        const report = { movie: offered(), movieFilter: filterable() };
        await tab('MusicAlbum');
        const year = page.querySelector('#invGroups input[data-key="year"]');
        year.checked = true;
        year.dispatchEvent(new window.Event('change', { bubbles: true }));
        await settle();
        music.open();
        await settle();
        report.music = offered();
        report.musicFilter = filterable();
        change(column(), 'artists', 'change');
        await settle();
        await tab('Movie');
        report.carried = column().value + '/' + filterable();
        window.close();
        return report;
    }

    if (mode === 'saving') {
        const tick = (key) => {
            const box = page.querySelector(`#invGroups input[data-key="${key}"]`);
            box.checked = !box.checked;
            box.dispatchEvent(new window.Event('change', { bubbles: true }));
        };
        click('#invColumnsBtn');
        await settle();
        const first = slow.columns = gate();
        tick('year');
        await settle();
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        tick('height');
        click('#invCsv');
        await settle();
        const report = { waiting: posted.length + '/' + fetched.length };
        slow.columns = null;
        first.open();
        await settle();
        report.sent = posted.map((one) => ['year', 'height'].filter((key) => JSON.parse(one.data).includes(key)).join('+')).join(',') + '/' + fetched.length;
        window.close();
        return report;
    }

    if (mode === 'refused') {
        click('#invCsv');
        download.open();
        await settle();
        const report = { told: [toasts.join(','), saved.length, disabled(), credentials.join(',')].join('/') };
        window.close();
        return report;
    }

    if (mode === 'crowd') {
        change(page.querySelector('#invExpand'), '1', 'change');
        await settle();
        const parents = requests().filter((url) => param(url, 'parentIds')).flatMap((url) => param(url, 'parentIds').split(','));
        const order = [...page.querySelectorAll('#invBody tr')].map((tr) => tr.getAttribute('data-id'));
        const report = { opened: [parents.length, new Set(parents).size, order.length,
            order.every((id, at) => at % 3 === 0 || id === order[at - at % 3] + '-' + at % 3)].join('/') };

        // Rows of 30 pixels under a view of 300, and a place that ends with the rows, as a browser keeps it.
        const scroller = page.querySelector('.invScroll');
        const drawn = () => [...page.querySelectorAll('#invBody tr')];
        let top = 0;
        Object.defineProperty(scroller, 'scrollTop', {
            get: () => (top = Math.max(0, Math.min(top, drawn().length * 30 - 300))),
            set: (value) => { top = value; },
        });
        scroller.getBoundingClientRect = () => ({ top: 0, bottom: 300 });
        window.HTMLTableRowElement.prototype.getBoundingClientRect = function () {
            const at = drawn().indexOf(this) * 30 - scroller.scrollTop;
            return { top: at, bottom: at + 30 };
        };
        const redraw = async () => {
            const box = page.querySelector('#invGroups input[data-key="year"]');
            change(box, box.checked = !box.checked, 'change');
            await settle();
        };
        const focused = () => drawn().indexOf(window.document.activeElement.closest('tr'));
        const twice = async (between, later) => {
            scroller.scrollTop = 9000;
            drawn()[300].querySelector('.invTwisty').focus();
            slow.children = gate();
            await redraw();
            const clamped = scroller.scrollTop;
            if (between) { scroller.scrollTop = between; }
            await redraw();
            if (later) { scroller.scrollTop = later; }
            slow.children.open();
            await settle();
            slow.children = null;
            return [clamped, scroller.scrollTop, focused()].join('/');
        };
        report.place = [await twice(), await twice(600), await twice(0, 600)].join();
        scroller.scrollTop = 900;
        change(page.querySelector('#invExpand'), '0', 'change');
        await settle();
        report.folded = String(scroller.scrollTop);
        window.close();
        return report;
    }

    if (mode === 'digits' || mode === 'lakh') {
        click('#invFilterBtn');
        await settle();
        const sent = [];
        for (const [column, value] of mode === 'lakh' ? [['audioSampleRate', '1,23,456']]
            : [['size', '\u0661\u066b\u0665'], ['audioSampleRate', '\u0664\u0668\u066c\u0660\u0660\u0660'], ['audioSampleRate', '48000'], ['audioSampleRate', '\u0966\uff11\uff10']]) {
            change(page.querySelector('#invFilters select'), column, 'change');
            await settle();
            change(page.querySelector('#invFilters input'), value, 'input');
            await typed();
            await settle();
            sent.push(JSON.parse(param(requests().at(-1), 'filters') || '[{}]')[0].value ?? 'none');
        }
        window.close();
        return { sent: sent.join('|') };
    }

    if (mode === 'early') {
        const before = requests().length;
        page.querySelectorAll('.invType')[1].dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        page.querySelectorAll('#invHead th')[1].dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        const report = { sorts: requests().slice(before).filter((url) => !param(url, 'parentIds')).map((url) => param(url, 'sortBy') || '-').join(',') };
        window.close();
        return report;
    }

    if (mode === 'rtl') {
        const cells = [...page.querySelectorAll('#invBody td')];
        const report = {
            bare: cells.filter((td) => [...td.childNodes].some((node) => node.nodeType === 3 && node.nodeValue)).length,
            name: page.querySelector('#invBody td a').dir,
            totals: page.querySelectorAll('#invTotals bdi').length,
        };
        window.close();
        return report;
    }

    if (mode === 'stuck') {
        const twisty = () => page.querySelector('#invBody .invTwisty');
        twisty().dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        const opened = twisty().getAttribute('aria-expanded');
        // Sorted while the children are on their way, and that request fails, so the rows stay.
        failing = true;
        page.querySelector('#invHead th').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        failing = false;
        held.open();
        await settle();
        const report = {
            opened: opened,
            after: twisty().getAttribute('aria-expanded'),
            children: page.querySelectorAll('#invBody tr[data-depth="1"]').length,
        };
        window.close();
        return report;
    }

    if (mode === 'undone') {
        const expand = page.querySelector('#invExpand');
        const size = page.querySelector('#invSize');
        const below = () => page.querySelectorAll('#invBody tr[data-depth="1"]').length;
        const tall = () => page.querySelector('.invScroll').classList.contains('invTall');
        const report = { tall: String(tall()) };
        failing = true;
        const usual = size.value;
        change(size, '250', 'change');
        await settle();
        report.size = String(size.value === usual);
        change(expand, '1', 'change');
        await settle();
        report.closed = expand.value + '/' + below();
        const box = page.querySelector('#invGroups input[data-key="year"]');
        slow.columns = { held: Promise.reject(new Error('no')) };
        change(box, box.checked = !box.checked, 'change');
        await settle();
        slow.columns = null;
        report.column = String(box.checked) + '/' + !!page.querySelector('#invHead th[data-key="year"]');
        failing = false;
        change(expand, '1', 'change');
        await settle();
        report.tall += ',' + tall();
        click('#invBody .invTwisty');
        report.tall += ',' + tall();
        change(expand, '0', 'change');
        await settle();
        toasts.length = 0;
        failing = 'below';
        change(expand, '1', 'change');
        await settle();
        report.below = expand.value + '/' + below() + '/' + toasts.length;
        failing = false;
        page.querySelector('#invHead th').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        const name = page.querySelector('#invGroups input[data-key="name"]');
        slow.columns = { held: Promise.reject(new Error('no')) };
        change(name, name.checked = false, 'change');
        await settle();
        slow.columns = null;
        report.unticked = String(/sortBy=(\w+)/.exec(window.location.hash)?.[1]);
        click('#invFilterBtn');
        change(page.querySelector('#invFilters input'), 'a', 'input');
        await typed();
        await settle();
        const listed = page.querySelectorAll('#invBody tr').length;
        failing = true;
        change(expand, '1', 'change');
        await settle();
        report.filtered = expand.value + '/' + (listed > 0 && page.querySelectorAll('#invBody tr').length === listed);
        window.close();
        return report;
    }

    if (mode === 'filter') {
        const twisties = () => page.querySelectorAll('#invBody .invTwisty').length;
        const before = twisties();
        // Expanded one level down, which is the level a filter then lists.
        change(page.querySelector('#invExpand'), '1', 'change');
        await settle();
        click('#invCsv');
        await settle();
        const opened = param(fetched.pop(), 'level');
        download.open();
        await settle();
        click('#invFilterBtn');
        await settle();
        const waiting = requests().length;
        change(page.querySelector('#invFilters select'), 'size', 'change');
        await typed();
        const idle = requests().length - waiting;
        change(page.querySelector('#invFilters input'), '1.5', 'input');
        await typed();
        await settle();
        const last = new URL(requests().pop(), 'http://localhost/');
        const report = {
            opened: opened,
            sent: last.searchParams.get('filters'),
            level: 'level=' + last.searchParams.get('level') + '&columnLevel=' + last.searchParams.get('columnLevel'),
            before: before,
            after: twisties(),
            idle: idle,
            button: page.querySelector('#invFilterBtn').textContent.trim(),
        };
        click('#invCsv');
        await settle();
        const file = new URL(fetched.pop(), 'http://localhost/');
        report.exported = ['level', 'columnLevel', 'filters']
            .map((key) => file.searchParams.get(key) === last.searchParams.get(key)).join(',');
        click('#invFilterAdd');
        await settle();
        report.capped = page.querySelector('#invFilterAdd').disabled;
        const second = () => page.querySelectorAll('#invFilters .invFilter')[1];
        change(second().querySelector('.invOp select'), 'empty', 'change');
        await settle();
        report.bare = new URL(requests().pop(), 'http://localhost/').searchParams.get('filters');
        report.valueless = second().querySelectorAll('input').length;
        click('#invFilters .invDrop');
        await settle();
        report.freed = page.querySelector('#invFilterAdd').disabled;
        click('#invFilters .invDrop');
        await settle();
        report.restored = twisties();
        window.close();
        return report;
    }

    if (mode === 'tree') {
        const depths = () => [...page.querySelectorAll('#invBody tr')].map((tr) => tr.getAttribute('data-depth')).join(',');
        click('#invBody .invTwisty');
        await settle();
        const opened = depths() + '/' + all('#invBody tr[data-depth="1"] td:first-child').join(',');
        click('#invBody .invTwisty');
        await settle();
        const report = { opened: opened, closed: depths() };
        window.close();
        return report;
    }

    if (mode === 'twice') {
        leave();
        await settle();
        const second = another();
        const schemas = asked.filter((url) => url.startsWith('Inventory/Schema')).length;
        second.dispatchEvent(new window.Event('pageshow'));
        await settle();
        const exported = fetched.length;
        second.querySelector('#invCsv').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        const report = {
            tabs: second.querySelectorAll('.invType').length,
            schemas: asked.filter((url) => url.startsWith('Inventory/Schema')).length - schemas,
            exports: fetched.length - exported,
        };
        window.close();
        return report;
    }

    if (mode === 'files') {
        const plain = param(requests().at(-1), 'level');
        click('#invFilterBtn');
        await settle();
        change(page.querySelector('#invFilters select'), 'size', 'change');
        await typed();
        change(page.querySelector('#invFilters input'), '1.5', 'input');
        await typed();
        await settle();
        const last = requests().at(-1);
        click('#invCsv');
        await settle();
        const report = { listed: [plain, param(last, 'level'), param(last, 'columnLevel'), param(fetched.at(-1), 'level')].join('/') };
        window.close();
        return report;
    }

    if (mode === 'views') {
        failing = true;
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        failing = false;
        const report = { unsorted: window.location.hash };
        const live = () => listening.filter((signal) => !(signal && signal.aborted)).length;
        leave();
        await settle();
        const second = another();
        second.dispatchEvent(new window.Event('pageshow'));
        await settle();
        report.labels = [...second.querySelectorAll('label[for]')].map((label) => second.contains(label.control)).join(',');
        report.named = [...second.querySelectorAll('label[for]')].map((label) => label.control.labels.length).join(',');
        report.gradient = second.contains(window.document.getElementById('invMarkGradient'));
        report.dialog = second.contains(window.document.getElementById(second.querySelector('dialog').getAttribute('aria-labelledby')));
        const before = live();
        page.dispatchEvent(new window.Event('viewdestroy'));
        page.remove();
        report.released = before - live();
        second.dispatchEvent(new window.Event('viewhide'));
        await settle();
        window.history.replaceState(null, '', '#/configurationpage?name=Inventory&filters='
            + encodeURIComponent(JSON.stringify([{ column: 'size', op: 'le', value: 500 }])));
        const sent = requests().length;
        const third = another();
        third.dispatchEvent(new window.Event('pageshow'));
        await settle();
        report.tiny = third.querySelector('#invFilters input').value + '|' + param(requests()[sent], 'filters');
        window.close();
        return report;
    }

    if (mode === 'address') {
        const report = { opened: window.location.hash };
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await typed();
        click('#invFilterBtn');
        await settle();
        change(page.querySelector('#invFilters select'), 'size', 'change');
        await settle();
        change(page.querySelector('#invFilters input'), '1.5', 'input');
        await typed();
        click('#invFilterAdd');
        click('#invNext');
        await settle();
        const written = window.location.hash;
        report.written = decodeURIComponent(written);
        const kept = () => [page.querySelectorAll('#invFilters .invFilter').length, param(requests().at(-1), 'startIndex'),
            window.location.hash === written].join('/');
        leave();
        await settle();
        show();
        await settle();
        report.again = kept();
        // The entry in the sidebar leads to the address without anything the page added.
        window.history.replaceState(null, '', '#/configurationpage?name=Inventory');
        leave();
        await settle();
        show();
        await settle();
        report.bare = kept();
        window.location.hash = '#/configurationpage?name=Inventory';
        await settle();
        report.clicked = kept();
        window.history.pushState(null, '', '#/configurationpage?name=Inventory');
        window.document.body.dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        report.pushed = kept();
        // Any other address of the page gets a view of its own from the web client.
        window.location.hash = '#/configurationpage?name=Inventory&mediaType=Series';
        await settle();
        report.other = all('.invType.selected').join(',');
        // A search typed just before the web client moves on is answered after the address has changed.
        window.history.replaceState(null, '', '#/dashboard');
        change(page.querySelector('#invSearch'), 'Bluer', 'input');
        await typed();
        report.elsewhere = window.location.hash;
        leave();
        await settle();
        const filters = [{ column: 'size', op: 'ge', value: 2147483648 }, { column: 'duration', op: 'le', value: '6.000000000000001' },
            { column: 'frameRate', op: 'ge', value: '23.976' },
            { column: 'quality', op: 'ge', value: '720p' }, { column: 'name', op: 'empty', value: 'x' },
            { column: 'interlaced', op: 'eq', value: 'maybe' }, { column: 'gone', op: 'eq', value: 'a' },
            { column: 'name', op: 'between', value: 'a' }, { column: 'height', op: 'ge', value: { x: 1 } },
            { column: 'name', op: 'contains', value: ['a'] }, { column: 'duration', op: 'ge', value: '1' + '0'.repeat(400) },
            { column: 'size', op: 'le', value: 'huge' }];
        const link = '#/configurationpage?name=Inventory&mediaType=Series&search=Night+Signal&sortBy=year&descending=true&filters='
            + encodeURIComponent(JSON.stringify(filters).replace('"huge"', '1' + '0'.repeat(400)));
        window.history.replaceState(null, '', link);
        window.document.documentElement.setAttribute('lang', 'de');
        const before = requests().length;
        const second = another();
        second.dispatchEvent(new window.Event('pageshow'));
        await settle();
        const sent = requests().slice(before);
        report.boxes = [...second.querySelectorAll('#invFilters .invFilter')]
            .map((row) => [...row.querySelectorAll('select, input')].map((node) => node.value).join(' ')).join('|');
        report.search = second.querySelector('#invSearch').value;
        report.sent = ['mediaType', 'search', 'filters'].map((key) => param(sent[0], key)).join('|');
        report.sorts = sent.map((url) => param(url, 'sortBy') || '-').join(',');
        report.cleaned = decodeURIComponent(window.location.hash);
        second.querySelector('.invFilter .invDrop').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        const moved = requests().length;
        change(second.querySelector('#invSearch'), 'Other', 'input');
        window.location.hash = link;
        await typed();
        report.reopened = [second.querySelector('#invSearch').value, second.querySelectorAll('#invFilters .invFilter').length,
            requests().slice(moved).map((url) => param(url, 'search') + ':' + (param(url, 'sortBy') || '-')).join(',')].join('/');
        second.dispatchEvent(new window.Event('viewhide'));
        await settle();
        window.history.replaceState(null, '', '#/configurationpage?name=Inventory&mediaType=Gone&sortBy=size&descending=true');
        const third = requests().length;
        another().dispatchEvent(new window.Event('pageshow'));
        await settle();
        report.unknown = ['mediaType', 'sortBy', 'descending'].map((key) => param(requests()[third], key)).join('|');
        window.close();
        return report;
    }

    if (mode === 'revisit') {
        page.querySelectorAll('#invHead th')[1].dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        click('#invNext');
        await settle();
        leave();
        await settle();
        show();
        await settle();
        const report = { asked: requests().pop().match(/sortBy=[^&]*&descending=\w+&startIndex=\d+/)[0] };
        window.close();
        return report;
    }

    if (mode === 'debounce') {
        click('#invNext');
        await settle();
        click('#invNext');
        await settle();
        click('#invFilterBtn');
        await settle();
        change(page.querySelector('#invFilters input'), 'a', 'input');
        // Paged back before the pause after typing is over.
        click('#invPrev');
        await settle();
        const report = { asked: 'startIndex=' + param(requests().pop(), 'startIndex') };
        await typed();
        report.pager = page.querySelector('#invPage').textContent.trim();
        window.close();
        return report;
    }

    if (mode === 'searched') {
        click('#invNext');
        await settle();
        click('#invNext');
        await settle();
        change(page.querySelector('#invSearch'), 'Blu', 'input');
        await typed();
        const report = { from: 'startIndex=' + param(requests().at(-1), 'startIndex') };
        hold = true;
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await typed();
        change(page.querySelector('#invSearch'), 'Blu', 'input');
        await typed();
        late.open();
        await settle();
        report.drawn = page.querySelectorAll('#invBody tr').length + '/' + page.querySelector('#invTotals').textContent.trim().split(' ').slice(0, 2).join(' ');
        window.close();
        return report;
    }

    if (mode === 'gone') {
        click('#invFilterBtn');
        await settle();
        change(page.querySelector('#invFilters select'), 'videoCodec', 'change');
        await settle();
        change(page.querySelector('#invFilters input'), 'h264', 'input');
        await typed();
        leave();
        await settle();
        const before = requests().length;
        show();
        await settle();
        const report = {
            asked: requests().length - before,
            button: page.querySelector('#invFilterBtn').textContent.trim(),
            rows: page.querySelectorAll('#invBody tr').length,
        };
        window.close();
        return report;
    }

    if (mode === 'units') {
        click('#invFilterBtn');
        await settle();
        const sent = [];
        const invalid = [];
        for (const [column, value] of [['duration', '90'], ['totalBitrate', '128'], ['sizePerHour', '2'],
            ['size', '1,5'], ['audioSampleRate', '48,000'], ['frameRate', '23,976'], ['size', '0,125'], ['size', 'abc'], ['dateAdded', '20245-01-01'], ['dateAdded', '2024-03-01'], ['interlaced', null],
            ['quality', null]]) {
            if (page.querySelector('#invFilters select').value !== column) {
                change(page.querySelector('#invFilters select'), column, 'change');
                await settle();
            }

            const box = page.querySelector('#invFilters input');
            if (value !== null) { change(box, value, 'input'); }
            await typed();
            const filters = param(requests().pop(), 'filters');
            sent.push(filters ? JSON.parse(filters)[0].value : 'none');
            invalid.push(box ? box.getAttribute('aria-invalid') : '-');
        }

        const classes = page.querySelectorAll('#invFilters select')[2];
        change(classes, '720p', 'change');
        await settle();
        const report = {
            sent: sent.join('|'),
            invalid: invalid.join('|'),
            classes: [...classes.options].map((option) => option.value).join(','),
            picked: JSON.parse(param(requests().pop(), 'filters'))[0].value,
        };
        window.close();
        return report;
    }

    if (mode === 'controls') {
        const header = (key) => page.querySelector(`#invHead th[data-key="${key}"]`);
        click('#invColumnsBtn');
        await settle();
        const year = page.querySelector('#invGroups input[data-key="year"]');
        year.checked = true;
        year.dispatchEvent(new window.Event('change', { bubbles: true }));
        await settle();
        const report = { ticked: posted.pop().data };
        header('size').dispatchEvent(new window.KeyboardEvent('keydown', { key: 'ArrowLeft', ctrlKey: true, bubbles: true }));
        await settle();
        report.moved = posted.pop().data;
        const sorted = [];
        for (const key of ['size', 'size', 'name']) {
            header(key).dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
            await settle();
            sorted.push(key + '=' + param(requests().pop(), 'descending'));
        }

        report.sorted = sorted.join(',');
        change(page.querySelector('#invSize'), '250', 'change');
        await settle();
        const last = requests().pop();
        report.size = posted.pop().url + '/' + param(last, 'startIndex') + ',' + param(last, 'limit');
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await typed();
        report.search = param(requests().pop(), 'search');
        window.close();
        return report;
    }

    if (mode === 'export') {
        click('#invCsv');
        await settle();
        const during = disabled() + ',' + spinning();
        // A click anywhere in the table while the file is still coming.
        page.querySelectorAll('.invType')[1].dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        download.open();
        await settle();
        const report = { during: during, after: disabled() + ',' + spinning(), saved: saved.at(-1) };
        window.close();
        return report;
    }

    const text = (selector) => (page.querySelector(selector)?.textContent ?? '').trim();
    const press = (node, key) => node.dispatchEvent(new window.KeyboardEvent('keydown', { key: key, bubbles: true }));
    const focused = () => window.document.activeElement.id || '-';
    const boxes = () => [...page.querySelectorAll('#invBody td.invPick input')];
    const picked = () => page.querySelector('#invPickCount').textContent;
    const pressed = () => page.querySelector('#invPickBtn').getAttribute('aria-pressed');
    const tab = async (index) => {
        page.querySelectorAll('.invType')[index].dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
    };
    const groups = () => [...page.querySelectorAll('#invTarget optgroup')]
        .map((group) => group.label + ':' + [...group.children].map((option) => option.textContent).join(',')).join('|');
    const submit = async () => {
        page.querySelector('#invDialogForm').requestSubmit();
        await settle();
    };

    if (mode === 'elsewhere') {
        const sent = (url) => param(url, 'mediaType') + '|' + (param(url, 'filters') || '-');
        const button = page.querySelector('#invFilterBtn');
        const badge = () => button.textContent.trim() + '|' + button.getAttribute('data-count');
        const rows = () => [...page.querySelectorAll('#invFilters .invFilter')];
        const dimmed = () => rows().map((row) => row.classList.contains('invIdle') + ':' + (row.querySelector('.invNote')?.textContent ?? '')).join(',');
        const report = { opened: sent(requests().at(-1)), badge: badge(), kept: decodeURIComponent(window.location.hash) };
        click('#invFilterBtn');
        await settle();
        report.dimmed = dimmed();
        click('#invCsv');
        await settle();
        report.exported = param(fetched.at(-1), 'filters') || '-';
        click('#invPickBtn');
        page.querySelector('#invPickPage').click();
        page.querySelector('#invPickAll').click();
        click('#invRemoveFrom');
        await settle();
        report.held = JSON.parse(posted.at(-1).data).All.Filters || '-';
        page.querySelector('#invDialog').close();
        click('#invPickBtn');
        await tab(0);
        report.movie = [sent(requests().at(-1)), badge(), dimmed()].join('/');
        await tab(2);
        const before = requests().length;
        rows()[1].querySelector('.invDrop').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        report.dropped = [decodeURIComponent(window.location.hash), requests().length - before, badge()].join('/');
        window.close();
        return report;
    }

    if (mode === 'capped') {
        const report = {
            rows: page.querySelectorAll('#invFilters .invFilter').length,
            sent: JSON.parse(param(requests().at(-1), 'filters')).length,
            kept: JSON.parse(new URLSearchParams(window.location.hash.split('?')[1]).get('filters')).length,
        };
        window.close();
        return report;
    }

    if (mode === 'toolbar') {
        const menu = page.querySelector('#invExportMenu');
        const report = {
            names: ['#invColumnsBtn', '#invFilterBtn', '#invPickBtn', '#invExportBtn', '#invPrev', '#invNext']
                .map((id) => page.querySelector(id).title + '=' + page.querySelector(id).textContent.trim()).join(','),
            pager: [!!page.querySelector('#invPrev svg'), page.querySelector('#invPrev').disabled,
                text('#invPage'), page.querySelector('#invNext').disabled].join('/'),
        };
        const where = () => (menu.hidden ? 'closed' : 'open') + ':' + focused();
        const steps = [];
        click('#invExportBtn');
        steps.push(where());
        press(window.document.activeElement, 'ArrowDown');
        steps.push(focused());
        press(window.document.activeElement, 'Escape');
        steps.push(where());
        click('#invExportBtn');
        window.document.body.dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        steps.push(menu.hidden ? 'closed' : 'open');
        click('#invExportBtn');
        page.querySelector('#invCsv').dispatchEvent(new window.FocusEvent('focusout', { bubbles: true, relatedTarget: page.querySelector('#invSearch') }));
        steps.push(menu.hidden ? 'closed' : 'open');
        click('#invExportBtn');
        click('#invOds');
        await settle();
        steps.push((menu.hidden ? 'closed' : 'open') + ':' + param(fetched.at(-1), 'format') + ':' + spinning());
        download.open();
        await settle();
        report.menu = steps.join(',');

        const filter = page.querySelector('#invFilterBtn');
        click('#invFilterBtn');
        await settle();
        change(page.querySelector('#invFilters input'), 'Blue', 'input');
        await typed();
        report.badge = [filter.getAttribute('data-count'), filter.getAttribute('aria-label'), filter.title].join('|');
        click('#invFilters .invDrop');
        await settle();
        report.unbadged = filter.hasAttribute('data-count') + '|' + filter.getAttribute('aria-label');

        const enabled = [];
        for (const index of [0, 3, 5]) {
            await tab(index);
            enabled.push(!page.querySelector('#invPickBtn').disabled);
        }
        report.pickable = enabled.join(',');
        window.close();
        return report;
    }

    if (mode === 'pick') {
        const head = () => page.querySelector('#invPickPage');
        const widen = page.querySelector('#invPickAll');
        const bar = () => page.querySelector('#invPickBar').style.display || 'shown';
        const away = bar();
        click('#invPickBtn');
        const report = {
            entered: [pressed(), away, bar(), page.querySelector('#invTypes').style.visibility,
                page.querySelectorAll('#invHead th.invPick').length, boxes().length, picked(),
                page.querySelector('#invAddTo').disabled].join('/'),
        };
        boxes()[0].click();
        report.one = [picked(), head().indeterminate, page.querySelector('#invBody tr').classList.contains('invPicked'),
            page.querySelector('#invAddTo').disabled, widen.style.display].join('/');
        head().click();
        report.page = [picked(), head().checked, head().indeterminate, widen.style.display, widen.textContent].join('/');
        widen.click();
        report.all = [picked(), widen.style.display].join('/');
        boxes()[1].click();
        report.except = picked();
        click('#invNext');
        await settle();
        report.turned = picked() + '/' + boxes().map((box) => box.checked).join(',');
        click('#invPrev');
        await settle();
        report.back = boxes().map((box) => box.checked).join(',');

        click('#invAddTo');
        await settle();
        const dialog = page.querySelector('#invDialog');
        report.groups = groups();
        report.fresh = [dialog.open, page.querySelector('#invTarget').value, page.querySelector('#invNameField').style.display || 'shown',
            page.querySelector('#invName').required].join('/');
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        report.existing = [page.querySelector('#invNameField').style.display, page.querySelector('#invName').required].join('/');
        const before = requests().length;
        await submit();
        report.allBody = posted.at(-1).data;
        report.done = [toasts.at(-1), dialog.open, pressed(), page.querySelectorAll('.invPick').length,
            requests().length - before].join('/');

        click('#invPickBtn');
        boxes()[0].click();
        boxes()[1].click();
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invTarget'), 'Playlist:', 'change');
        change(page.querySelector('#invName'), 'Draft', 'input');
        press(page.querySelector('#invDialogOk'), 'Escape');
        report.escaped = pressed();
        click('#invDialogCancel');
        click('#invAddTo');
        await settle();
        report.reopened = page.querySelector('#invTarget').value + '/' + page.querySelector('#invName').value;
        change(page.querySelector('#invTarget'), 'Playlist:', 'change');
        const sent = posted.length;
        change(page.querySelector('#invName'), '   ', 'input');
        await submit();
        report.blank = posted.length - sent;
        change(page.querySelector('#invName'), ' .hack ', 'input');
        await submit();
        report.dotted = (posted.length - sent) + '/' + page.querySelector('#invName').validationMessage;
        change(page.querySelector('#invName'), '.hack', 'input');
        report.retyped = page.querySelector('#invName').validationMessage;
        await submit();
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        report.switched = page.querySelector('#invName').validationMessage;
        change(page.querySelector('#invTarget'), 'Playlist:', 'change');
        change(page.querySelector('#invName'), ' Rock $& Mix ', 'input');
        answer.Skipped = 3;
        await submit();
        report.tickedBody = posted.at(-1).data;
        report.toast = toasts.at(-1);
        click('#invPickBtn');
        boxes()[0].click();
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        answer.Count = 0;
        answer.Skipped = 0;
        await submit();
        report.already = toasts.at(-1);
        click('#invPickBtn');
        boxes()[0].click();
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invTarget'), 'Playlist:', 'change');
        change(page.querySelector('#invName'), 'Silence', 'input');
        answer.fail = { status: 422 };
        await submit();
        report.unfit = [toasts.at(-1), picked()].join('/');
        answer.fail = false;
        click('#invPickBtn');

        const leaving = [];
        click('#invPickBtn');
        boxes()[0].click();
        click('#invPickBtn');
        leaving.push(pressed() + ':' + page.querySelectorAll('.invPick').length + ':' + bar());
        click('#invPickBtn');
        boxes()[0].click();
        page.querySelector('#invPickEnd').focus();
        click('#invPickEnd');
        leaving.push(pressed() + ':' + page.querySelectorAll('.invPick').length + ':' + focused());
        click('#invPickBtn');
        boxes()[0].click();
        press(page.querySelector('#invSearch'), 'Escape');
        leaving.push(pressed());
        boxes()[0].focus();
        press(boxes()[0], 'Escape');
        leaving.push(pressed() + ':' + focused());
        click('#invPickBtn');
        leaving.push(picked());
        await tab(1);
        leaving.push(pressed());
        report.leaving = leaving.join(',');
        window.close();
        return report;
    }

    if (mode === 'scope') {
        change(page.querySelector('#invSize'), '50', 'change');
        await settle();
        click('#invPickBtn');
        page.querySelector('#invPickPage').click();
        const report = { whole: picked() + '/' + page.querySelector('#invPickAll').style.display };
        page.querySelector('#invPickPage').click();
        boxes()[1].click();
        boxes()[4].dispatchEvent(new window.MouseEvent('click', { bubbles: true, shiftKey: true }));
        report.range = picked() + '/' + boxes().map((box) => (box.checked ? 1 : 0)).join('');
        boxes()[2].dispatchEvent(new window.MouseEvent('click', { bubbles: true, shiftKey: true }));
        report.unranged = picked() + '/' + boxes().map((box) => (box.checked ? 1 : 0)).join('');
        change(page.querySelector('#invSize'), '2', 'change');
        await settle();
        page.querySelector('#invPickPage').click();
        page.querySelector('#invPickAll').click();
        const all = picked();
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await typed();
        await settle();
        report.searched = all + '/' + picked() + '/' + pressed();
        boxes()[0].click();
        change(page.querySelector('#invSearch'), 'Night', 'input');
        await typed();
        await settle();
        page.querySelector('#invPickPage').click();
        report.across = picked();
        page.querySelector('#invPickAll').click();
        report.across += '/' + picked();
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        await submit();
        report.across += '/' + JSON.parse(posted.at(-1).data).Ids.join() + '/' + JSON.parse(posted.at(-1).data).All.Search;

        const search = async (text) => {
            change(page.querySelector('#invSearch'), text, 'input');
            await typed();
            await settle();
        };
        const whole = async () => {
            page.querySelector('#invPickPage').click();
            page.querySelector('#invPickAll').click();
            await settle();
            return picked();
        };
        click('#invPickBtn');
        await search('');
        click('#invNext');
        await settle();
        click('#invNext');
        await settle();
        boxes()[1].click();
        await search('Night');
        report.later = await whole();
        await search('Blue');
        boxes()[0].click();
        await search('Night');
        report.later += '/' + await whole();
        await search('Blue');
        report.later += '/' + picked() + '/' + boxes()[0]?.checked;

        failing = true;
        await search('Lost');
        const lost = [toasts.at(-1), picked(), boxes().length, pressed()].join('/');
        failing = false;
        await search('');
        report.failed = lost + '/' + boxes()[0]?.checked;

        slow.items = gate();
        change(page.querySelector('#invSearch'), 'Night', 'input');
        await typed();
        boxes()[1].click();
        slow.items.open();
        await settle();
        slow.items = null;
        report.loading = await whole();

        const unanswered = async () => {
            await search('Blue');
            for (const box of boxes()) { if (box.checked) { box.click(); } }
            answer.unlisted = true;
            await search('');
            click('#invNext');
            await settle();
            click('#invNext');
            await settle();
            boxes()[1].click();
            await search('Night');
            const count = await whole();
            answer.unlisted = false;
            return count;
        };
        report.again = await unanswered();
        boxes()[0].click();
        boxes()[0].click();
        await settle();
        report.again += '/' + picked();
        report.unlisted = await unanswered();
        slow.listed = gate();
        boxes()[0].click();
        boxes()[0].click();
        await search('Blue');
        slow.listed.open();
        await settle();
        slow.listed = null;
        report.unlisted += '/' + picked();
        await search('Night');
        report.unlisted += '/' + await whole();

        click('#invPickBtn');
        slow.items = gate();
        await tab(1);
        const waiting = page.querySelector('#invPickBtn').disabled;
        slow.items.open();
        await settle();
        report.switched = waiting + '/' + page.querySelector('#invPickBtn').disabled;

        slow.items = gate();
        failing = true;
        tab(0);
        tab(1);
        slow.items.open();
        await settle();
        failing = false;
        slow.items = null;
        report.returned = page.querySelector('#invPickBtn').disabled + '/' + page.querySelector('.invType.selected').getAttribute('data-type');

        await tab(0);
        click('#invPickBtn');
        boxes()[0].click();
        window.history.replaceState(null, '', '#/configurationpage?name=Inventory&mediaType=MusicAlbum');
        show();
        await settle();
        report.linked = page.querySelector('.invType.selected').getAttribute('data-type') + '/' + picked() + '/' + pressed();
        window.close();
        return report;
    }

    if (mode === 'cuts') {
        const state = () => picked() + '/' + boxes().map((box) => (box.checked ? 1 : 0)).join('');
        const sort = (key) => page.querySelector(`#invHead th[data-key="${key}"]`).dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        click('#invBody .invTwisty');
        await settle();
        click('#invPickBtn');
        const report = { named: boxes().slice(0, 2).map((box) => box.getAttribute('aria-label')).join() };
        boxes()[2].click();
        report.version = state();
        boxes()[1].click();
        report.version += ',' + state();
        page.querySelector('#invPickPage').click();
        page.querySelector('#invPickAll').click();
        boxes()[1].click();
        report.all = state();
        boxes()[2].click();
        report.all += ',' + state();
        change(page.querySelector('#invExpand'), '1', 'change');
        await settle();
        page.querySelector('#invPickPage').click();
        change(page.querySelector('#invSize'), '100', 'change');
        await settle();
        change(page.querySelector('#invSearch'), 'cut', 'input');
        await typed();
        await settle();
        report.items = page.querySelector('#invTotals').textContent.split(' · ')[0] + '/' + page.querySelector('#invPage').textContent;
        boxes()[1].focus();
        sort('size');
        await settle();
        report.items += '/' + (window.document.activeElement === boxes()[1]);
        boxes()[2].click();
        report.found = state();
        page.querySelector('#invPickPage').click();
        report.found += ',' + state();
        change(page.querySelector('#invSize'), '2', 'change');
        await settle();
        report.items += '/' + page.querySelector('#invPage').textContent + '/' + page.querySelector('#invPickAll').textContent;
        page.querySelector('#invPickAll').click();
        await settle();
        report.found += ',' + state();
        boxes()[0].click();
        click('#invNext');
        await settle();
        boxes()[1].click();
        report.found += ',' + state() + '/' + page.querySelector('#invAddTo').disabled;
        boxes()[0].click();
        change(page.querySelector('#invSearch'), '', 'input');
        await typed();
        await settle();
        report.found += ',' + state();
        change(page.querySelector('#invExpand'), '1', 'change');
        await settle();
        boxes()[1].focus();
        sort('size');
        await settle();
        report.focus = window.document.activeElement === boxes()[1];
        window.close();
        return report;
    }

    if (mode === 'remove') {
        click('#invPickBtn');
        boxes()[1].click();
        click('#invRemoveFrom');
        await settle();
        const dialog = page.querySelector('#invDialog');
        const report = { nothing: toasts.at(-1) + '/' + dialog.open };
        boxes()[0].click();
        click('#invRemoveFrom');
        await settle();
        report.groups = groups() + '/' + (page.querySelector('#invNameField').style.display || 'shown');
        answer.Count = 1;
        answer.Skipped = 0;
        await submit();
        report.body = posted.at(-1).data;
        report.toast = toasts.at(-1);

        targets.Playlists = [{ Id: 'p1', Name: 'Road trip' }];
        click('#invPickBtn');
        page.querySelector('#invPickPage').click();
        page.querySelector('#invPickAll').click();
        click('#invRemoveFrom');
        await settle();
        report.held = posted.at(-1).data;
        report.playlists = groups();
        change(page.querySelector('#invTarget'), 'Playlist:p1', 'change');
        await submit();
        report.unlisted = posted.at(-1).data + '/' + toasts.at(-1);

        await tab(3);
        click('#invPickBtn');
        boxes()[0].click();
        click('#invAddTo');
        await settle();
        report.books = groups();
        change(page.querySelector('#invName'), 'Shelf', 'input');
        answer.fail = true;
        const before = requests().length;
        await submit();
        report.failed = [toasts.at(-1), dialog.open, pressed(), picked(), requests().length - before].join('/');
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invName'), 'Shelf', 'input');
        answer.fail = { status: 422 };
        await submit();
        report.unfit = [toasts.at(-1), dialog.open, picked()].join('/');
        page.querySelector('#invPickPage').click();
        click('#invRemoveFrom');
        await settle();
        await submit();
        report.kept = toasts.at(-1);
        window.close();
        return report;
    }

    if (mode === 'late') {
        const dialog = page.querySelector('#invDialog');
        const widen = page.querySelector('#invPickAll');
        click('#invPickBtn');
        page.querySelector('#invPickPage').click();
        slow.targets = gate();
        click('#invAddTo');
        await settle();
        boxes()[1].click();
        slow.targets.open();
        await settle();
        const report = { unticked: dialog.open + '/' + picked() };
        boxes()[1].click();
        widen.click();
        slow.targets = gate();
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await typed();
        await settle();
        slow.targets.open();
        await settle();
        report.searched = dialog.open + '/' + picked();

        boxes()[0].click();
        const since = asked.length;
        change(page.querySelector('#invSearch'), 'Night', 'input');
        click('#invAddTo');
        await settle();
        report.typed = asked.slice(since).map((url) => url.split('?')[0] + (param(url, 'search') ? '=' + param(url, 'search') : '')).join(',')
            + '/' + dialog.open;

        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        slow.posted = gate();
        await submit();
        const cancel = new window.Event('cancel', { cancelable: true });
        dialog.dispatchEvent(cancel);
        page.querySelector('#invDialogCancel').click();
        // The button under the caret is disabled, which drops the focus to the body.
        const escape = new window.KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true });
        window.document.body.dispatchEvent(escape);
        report.sending = [dialog.open, page.querySelector('#invDialogCancel').disabled, cancel.defaultPrevented,
            escape.defaultPrevented, pressed()].join('/');
        slow.posted.open();
        await settle();
        report.sent = [dialog.open, pressed(), page.querySelector('#invDialogCancel').disabled].join('/');

        click('#invPickBtn');
        page.querySelector('#invPickPage').click();
        const offered = widen.style.display + ':' + widen.textContent;
        slow.items = gate();
        change(page.querySelector('#invSearch'), '', 'input');
        await typed();
        await settle();
        report.loading = offered + '/' + widen.style.display;
        slow.items.open();
        await settle();
        report.loaded = widen.style.display + ':' + widen.textContent;

        click('#invAddTo');
        await settle();
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        slow.posted = gate();
        await submit();
        const told = toasts.length;
        leave();
        slow.posted.open();
        await settle();
        report.left = toasts.length - told;
        show();
        await settle();
        if (!page.querySelector('#invPickPage')) { click('#invPickBtn'); }
        if (!page.querySelector('#invPickPage').checked) { page.querySelector('#invPickPage').click(); }
        widen.click();
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        await submit();
        const { SortBy, Descending } = JSON.parse(posted.at(-1).data).All;
        report.order = String(param(requests().at(-1), 'sortBy') === SortBy && param(requests().at(-1), 'descending') === String(Descending) && SortBy === 'size');
        window.close();
        return report;
    }

    if (mode === 'pages') {
        const widen = page.querySelector('#invPickAll');
        const head = () => page.querySelector('#invPickPage');
        const turn = async (selector) => {
            click(selector);
            await settle();
        };
        click('#invPickBtn');
        head().click();
        widen.click();
        await turn('#invNext');
        head().click();
        const report = { header: picked() + '/' + boxes().map((box) => box.checked).join(',') };
        await turn('#invPrev');
        report.others = boxes().map((box) => box.checked).join(',');
        head().click();
        await turn('#invNext');
        await turn('#invNext');
        head().click();
        await turn('#invNext');
        boxes()[0].click();
        report.last = picked();
        head().click();
        report.again = [picked(), widen.style.display, widen.textContent].join('/');
        widen.click();
        for (let left = 4; left > 0; left--) {
            head().click();
            if (left > 1) { await turn('#invPrev'); }
        }
        report.emptied = picked();
        head().click();
        report.emptied += '/' + widen.style.display;
        window.close();
        return report;
    }

    if (mode === 'dialog') {
        const add = page.querySelector('#invAddTo');
        const targeted = () => asked.concat(posted.map((one) => one.url)).filter((url) => url.startsWith('Inventory/Targets')).length;
        const tick = () => {
            if (!page.querySelector('#invPickPage')) { click('#invPickBtn'); }
            if (!page.querySelector('#invPickPage').checked) { page.querySelector('#invPickPage').click(); }
        };
        tick();
        add.click();
        await settle();
        const opened = page.querySelector('#invDialog').open;
        leave();
        const report = { left: opened + '/' + page.querySelector('#invDialog').open };
        show();
        await settle();
        tick();
        let refuse;
        const held = () => { slow.targets = { held: new Promise((_, no) => { refuse = () => no(new Error('no')); }) }; };
        held();
        add.focus();
        const before = targeted();
        add.click();
        page.querySelector('#invRemoveFrom').click();
        add.click();
        // A browser takes the focus off a button that is disabled.
        window.document.activeElement.blur();
        toasts.length = 0;
        refuse();
        await settle();
        report.once = (targeted() - before) + '/' + toasts.length + '/' + focused();
        held();
        add.click();
        leave();
        report.idle = spinning() + '/' + add.disabled;
        toasts.length = 0;
        refuse();
        await settle();
        slow.targets = null;
        show();
        await settle();
        tick();
        add.click();
        await settle();
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        answer.fail = true;
        slow.posted = gate();
        await submit();
        leave();
        report.idle += ',' + spinning() + '/' + page.querySelector('#invDialogCancel').disabled;
        slow.posted.open();
        await settle();
        answer.fail = false;
        slow.posted = null;
        report.quiet = String(toasts.length);
        show();
        await settle();
        tick();
        page.querySelector('#invPickAll').click();
        const asking = targeted();
        change(page.querySelector('#invSearch'), 'Night', 'input');
        add.click();
        await settle();
        report.dropped = picked() + '/' + (targeted() - asking);
        change(page.querySelector('#invSearch'), '', 'input');
        await typed();
        click('#invFilterBtn');
        await settle();
        tick();
        change(page.querySelector('#invFilters input'), 'a', 'input');
        add.click();
        await settle();
        report.filtered = String(param(requests().at(-1), 'filters'));
        window.close();
        return report;
    }

    if (mode === 'overcount') {
        click('#invPickBtn');
        change(page.querySelector('#invSearch'), 'Blue', 'input');
        await typed();
        await settle();
        boxes()[0].click();
        change(page.querySelector('#invSearch'), '', 'input');
        await typed();
        await settle();
        click('#invNext');
        await settle();
        page.querySelector('#invPickPage').click();
        page.querySelector('#invPickAll').click();
        click('#invAddTo');
        await settle();
        const report = { all: picked() };
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        await submit();
        report.body = posted.at(-1)?.data;
        window.close();
        return report;
    }

    if (mode === 'markup') {
        const link = () => page.querySelector('#invBody td.name a');
        click('#invPickBtn');
        const report = {
            names: [page.querySelectorAll('#invBody img').length, link().textContent === markup,
                boxes()[0].getAttribute('aria-label') === 'Select ' + markup,
                page.querySelector('#invBody .invTwisty').getAttribute('aria-label').endsWith(markup)].join('/'),
        };
        boxes()[0].click();
        click('#invAddTo');
        await settle();
        const option = page.querySelector('#invTarget option[value="Collection:c1"]');
        report.target = [page.querySelectorAll('#invDialog img').length, option.textContent === markup].join('/');
        page.querySelector('#invDialog').close();
        const old = link();
        old.focus();
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        report.focused = (link() !== old) + '/' + (window.document.activeElement === link());
        const second = boxes()[1];
        second.focus();
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        report.focused += '/' + (boxes()[1] !== second) + '/' + (window.document.activeElement === boxes()[1]);
        window.close();
        return report;
    }

    if (mode === 'mingled') {
        click('#invPickBtn');
        click('#invBody .invTwisty');
        await settle();
        page.querySelector('#invBody tr[data-depth="1"] td.invPick input').click();
        change(page.querySelector('#invExpand'), '1', 'change');
        await settle();
        click('#invFilterBtn');
        await settle();
        change(page.querySelector('#invFilters input'), 'a', 'input');
        await typed();
        await settle();
        const report = { flat: picked() + '/' + boxes().map((box) => box.checked).join(',') };
        click('#invNext');
        await settle();
        page.querySelector('#invPickPage').click();
        const widen = page.querySelector('#invPickAll');
        report.page = picked() + '/' + widen.style.display;
        widen.click();
        await settle();
        report.all = picked();
        click('#invPrev');
        await settle();
        boxes()[0].click();
        report.unticked = picked();
        click('#invAddTo');
        await settle();
        change(page.querySelector('#invTarget'), 'Collection:c1', 'change');
        await submit();
        report.body = posted.at(-1).data;
        window.close();
        return report;
    }

    if (mode === 'nested') {
        const rows = () => [...page.querySelectorAll('#invBody tr')]
            .map((tr) => tr.getAttribute('data-depth') + (tr.querySelector('td.invPick input') ? 'x' : '-')).join(',');
        const pick = async (target) => {
            change(page.querySelector('#invTarget'), target, 'change');
            await submit();
            return posted.at(-1).data;
        };
        click('#invPickBtn');
        click('#invBody .invTwisty');
        await settle();
        const report = { opened: rows() };
        page.querySelector('#invBody tr[data-depth="1"] td.invPick input')?.click();
        report.child = picked() + '/' + page.querySelector('#invBody tr[data-depth="1"]').classList.contains('invPicked');
        page.querySelector('#invPickPage').click();
        page.querySelector('#invPickAll').click();
        report.kept = picked();
        click('#invAddTo');
        await settle();
        report.keptBody = await pick('Collection:c1');

        // Reads of the table while a level opens, which have to stay the same however many rows it opens under.
        const reads = { count: 0 };
        for (const kind of [window.Element, window.Document]) {
            const native = kind.prototype.querySelectorAll;
            kind.prototype.querySelectorAll = function (selector) {
                reads.count++;
                return native.call(this, selector);
            };
        }
        const opening = async () => {
            change(page.querySelector('#invExpand'), '0', 'change');
            await settle();
            reads.count = 0;
            change(page.querySelector('#invExpand'), '1', 'change');
            await settle();
            return reads.count;
        };
        const walks = [];
        for (const on of [false, true]) {
            if (on) {
                click('#invPickBtn');
                report.boxed = rows();
            }
            const few = await opening();
            change(page.querySelector('#invSize'), '50', 'change');
            await settle();
            const many = await opening();
            walks.push(many - few + ':' + rows().split(',').filter((row) => row.endsWith(on ? 'x' : '-')).length);
            change(page.querySelector('#invSize'), '2', 'change');
            await settle();
        }
        report.walks = walks.join(',');
        const inner = () => page.querySelector('#invBody tr[data-depth="1"] td.invPick input');
        const left = inner();
        left.focus();
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        report.inner = (inner() !== left) + '/' + (window.document.activeElement === inner());
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();

        click('#invFilterBtn');
        await settle();
        change(page.querySelector('#invFilters input'), 'a', 'input');
        await typed();
        await settle();
        page.querySelector('#invPickPage').click();
        page.querySelector('#invPickAll').click();
        page.querySelector('#invHead th[data-key="size"]').dispatchEvent(new window.MouseEvent('click', { bubbles: true }));
        await settle();
        report.sorted = picked();
        click('#invAddTo');
        await settle();
        report.listedBody = await pick('Collection:c1');
        const dropped = [];
        for (const step of [
            () => change(page.querySelector('#invFilters input'), 'ab', 'input'),
            () => change(page.querySelector('#invExpand'), '0', 'change'),
        ]) {
            click('#invPickBtn');
            page.querySelector('#invPickPage').click();
            page.querySelector('#invPickAll').click();
            const all = picked();
            step();
            await typed();
            await settle();
            dropped.push(all + ':' + picked());
            click('#invPickBtn');
        }
        report.dropped = dropped.join(',');

        const widen = page.querySelector('#invPickAll');
        click('#invPickBtn');
        page.querySelector('#invPickPage').click();
        const offered = widen.style.display;
        slow.items = gate();
        change(page.querySelector('#invExpand'), '1', 'change');
        await settle();
        report.relisting = offered + '/' + widen.style.display;
        slow.items.open();
        await settle();
        window.close();
        return report;
    }

    const grid = [...page.querySelectorAll('#invBody tr')]
        .map((tr) => [...tr.children].map((td) => td.textContent.trim()).join(' | '));

    const report = {
        query: asked.filter((url) => url.startsWith('Inventory/Items'))[0] ?? '',
        headers: all('#invHead th').join(','),
        rows: grid.length,
        tabs: all('.invType').join(','),
        link: page.querySelector('#invBody a')?.getAttribute('href') ?? '',
        brand: ['href', 'target', 'rel'].map((key) => page.querySelector('.invBrand a').getAttribute(key))
            .concat(text('.invBrand a')).join('|'),
        grid: grid.join(' / '),
        totals: text('#invTotals'),
        counted: text('#invTotals').split(' ').slice(0, 2).join(' '),
        pager: text('#invPage'),
        spinningWhileLoading: waiting,
        spinningAfterwards: spinning(),
    };
    window.close();
    return report;
}

const ids = read(itemFiles[0]).Rows.map((row) => row.Id);
const listing = (level, filters, except, sortBy = 'name') => ({ MediaType: 'Movie', Level: level, Search: '', Filters: filters, SortBy: sortBy, Descending: sortBy !== 'name', Except: except });
const linked = [{ column: 'size', op: 'ge', value: '2147483648' }, { column: 'duration', op: 'le', value: '6' },
    { column: 'frameRate', op: 'ge', value: '23.976' },
    { column: 'quality', op: 'ge', value: '720p' }, { column: 'name', op: 'empty' }];
const wanted = {
    page: {
        query: 'Inventory/Items?mediaType=Movie&level=Movie&columnLevel=Movie&search=&filters=&sortBy=&descending=false&startIndex=0&limit=2&culture=en',
        headers: 'Name,Size,Duration,Size/hour,Video codec,Interlaced',
        rows: '7',
        tabs: 'Movies 7,Series 3,Music 3,Books 2,Audiobooks 5,Photos 3',
        link: '#/details?id=' + ids[0] + '&serverId=server',
        brand: 'https://github.com/ivenos/jellyfin_inventory|_blank|noopener noreferrer|Inventory',
        counted: '7 items',
        pager: '1 / 4',
        spinningWhileLoading: '1',
        spinningAfterwards: '0',
    },
    one: { rows: '1', counted: '1 item' },
    // Values chosen so every formatting rule has one case it alone can satisfy.
    exact: {
        grid: [
            'Exactly one gibibyte | 1.00 GB | 45 s | 3.73 GB | 128 kbit/s | 3/1/2024 | Yes | 1,234,567 | 2024',
            'One byte short of it | 1.00 GB | 1 h 0 min |  | 1.50 Mbit/s |  | No | 0 | ',
            'Children that disagree | Mixed | Mixed | Mixed | Mixed | Mixed | Mixed | 2 | Mixed',
        ].join(' / '),
        totals: '3 items · 2.00 GB · 1 h 1 min',
        pager: '1 / 2',
    },
    hide: { busy: '1', stranded: '0' },
    export: { during: 'true,true,1', after: 'false,false,0', saved: 'inventory-sent.csv' },
    stale: { overlay: '0', tabs: 'New Movies 7,New Series 3,New Music 3,New Books 2,New Audiobooks 5,New Photos 3' },
    overlay: { locked: 'true/false', pending: '1', settled: '0', tabs: 'New Movies 7,New Series 3,New Music 3,New Books 2,New Audiobooks 5,New Photos 3' },
    hung: { during: 'true,true', after: 'false,false', spinning: '0' },
    failed: { message: 'Could not load the inventory.', shown: 'true', columns: 'true', dead: 'true,false,false,false,true,true' },
    down: { message: 'Could not load the inventory.', shown: 'true', columns: 'true', dead: 'true,true,true,true,true,true' },
    vacant: { message: 'Nothing here.', shown: 'true', columns: 'true', dead: 'true,true,true,true,true,true' },
    retry: { pager: '1 / 4', blank: 'false', asked: 'startIndex=2', sorted: 'sortBy=&descending=false&startIndex=4', revisit: '1' },
    stuck: { opened: 'true', after: 'false', children: '0' },
    beyond: { asked: '2,0', rows: '2', pager: '1 / 1' },
    filter: {
        opened: 'Child',
        sent: '[{"column":"size","op":"ge","value":"1610612736"}]',
        level: 'level=Child&columnLevel=Movie',
        before: '7',
        after: '0',
        idle: '0',
        button: 'Filters (1)',
        exported: 'true,true,true',
        capped: 'true',
        bare: '[{"column":"size","op":"ge","value":"1610612736"},{"column":"name","op":"empty"}]',
        valueless: '0',
        freed: 'false',
        restored: '7',
    },
    tree: { opened: '0,1,1,0,0,0,0,0,0/child 1,child 2', closed: '0,0,0,0,0,0,0' },
    twice: { tabs: '6', schemas: '1', exports: '1' },
    revisit: { asked: 'sortBy=size&descending=true&startIndex=2' },
    debounce: { asked: 'startIndex=0', pager: '1 / 4' },
    gone: { asked: '1', button: 'Filters', rows: '7' },
    units: {
        sent: '5400|128000|2147483648|1610612736|48000|23.976|134217728|none|none|2024-03-01|true|144p',
        invalid: 'false|false|false|false|false|false|false|true|true|false|-|-',
        classes: '144p,240p,360p,384p,404p,480p,540p,576p,720p,1080p,1440p,4K,8K',
        picked: '720p',
    },
    scroll: { kept: '300', turned: '0', sideways: '200/0' },
    controls: {
        ticked: '["name","year","size","duration","sizePerHour","videoCodec","interlaced"]',
        moved: '["size","name","duration","sizePerHour","videoCodec","interlaced"]',
        sorted: 'size=true,size=false,name=false',
        size: 'Inventory/PageSize?size=250&culture=en/0,250',
        search: 'Blue',
    },
    early: { sorts: '-' },
    rtl: { bare: '0', name: 'auto', totals: '3' },
    columns: {
        movie: 'duplicates,videoCodec,interlaced,height,audioCodec,subtitleTracks',
        movieFilter: 'duplicates,videoCodec,interlaced,height,audioCodec,subtitleTracks',
        music: 'artists,duplicates,audioCodec,subtitleTracks',
        musicFilter: 'artists,duplicates,audioCodec',
        carried: 'artists/artists,duplicates,videoCodec,interlaced,height,audioCodec,subtitleTracks',
    },
    within: { shown: 'true/true/true' },
    elsewhere: {
        opened: 'MusicAlbum|' + JSON.stringify([everywhere]),
        badge: 'Filters (1)|1',
        kept: decodeURIComponent(links.elsewhere),
        dimmed: 'false:,true:' + (schema.Strings.FilterNotInTab ?? 'Does not apply in this tab'),
        exported: JSON.stringify([everywhere]),
        held: JSON.stringify([everywhere]),
        movie: 'Movie|' + JSON.stringify([everywhere, videoOnly]) + '/Filters (2)|2/false:,false:',
        dropped: decodeURIComponent(bookmark('MusicAlbum', [everywhere])) + '/0/Filters (1)|1',
    },
    capped: { rows: String(schema.MaxFilters), sent: String(schema.MaxFilters), kept: String(schema.MaxFilters) },
    switch: { selected: 'Series 3', rows: '0', headers: '0', totals: '', columns: 'true', select: 'true', boxes: '0', pager: '/true/true' },
    kept: { fine: '1/Blue/0', rows: '1/Blue/1' },
    undone: { tall: 'false,true,false', size: 'true', closed: '0/0', column: 'false/false',
        below: '0/0/1', unticked: 'name', filtered: '0/true' },
    offline: { rows: '2', filters: 'false', select: 'false', locked: 'false', overlay: '0', turned: '2/2', typed: 'Blue/0', blank: 'true', sorted: 'true', picks: 'true/true', next: '4', resized: '3/3', nothing: 'true', outdated: '0/true' },
    typing: { kept: 'Blue /Blue:size', offered: 'false,false,false,false/true,true,true,true' },
    saving: { waiting: '1/0', sent: 'year,year+height/1' },
    refused: { told: 'Could not export the inventory./0/false,false/MediaBrowser Token="token"' },
    crowd: { opened: '120/120/360/true', place: '3300/9000/300,3300/1800/300,3300/600/300', folded: '300' },
    dates: { shown: '1.3.2024|01/03/2024|1.3.2024|1.3.2024', label: 'Select Day' },
    digits: { sent: '1610612736|48000|48000|10' },
    lakh: { sent: '123456' },
    markup: { names: '0/true/true/true', target: '0/true', focused: 'true/true/true/true' },
    mingled: {
        flat: '1 selected/true,false',
        page: '3 selected/',
        all: 'All 4 selected',
        unticked: '3 selected',
        body: JSON.stringify({ Kind: 'Collection', Remove: false, Id: 'c1', Name: null, Ids: [],
            All: listing('Child', JSON.stringify([{ column: 'name', op: 'contains', value: 'a' }]), [ids[0] + '-1']) }),
    },
    files: { listed: 'Movie/Version/Movie/Version' },
    views: {
        unsorted: '#/configurationpage?name=Inventory&mediaType=Movie',
        labels: 'true,true,true,true',
        named: '1,1,1,1',
        gradient: 'true',
        dialog: 'true',
        released: '4',
        tiny: '0.000000465661287308|' + JSON.stringify([{ column: 'size', op: 'le', value: '500' }]),
    },
    searched: { from: 'startIndex=0', drawn: '7/7 items' },
    address: {
        opened: '#/configurationpage?name=Inventory&mediaType=Movie',
        written: '#/configurationpage?name=Inventory&mediaType=Movie&search=Blue&filters='
            + JSON.stringify([{ column: 'size', op: 'ge', value: '1610612736' }]) + '&sortBy=size&descending=true',
        again: '2/2/true',
        bare: '2/2/true',
        clicked: '2/2/true',
        pushed: '2/2/true',
        other: 'Movies 7',
        elsewhere: '#/dashboard',
        boxes: 'size ge 2|duration le 0,1|frameRate ge 23,976|quality ge 720p|name empty',
        search: 'Night Signal',
        sent: 'Series|Night Signal|' + JSON.stringify(linked),
        sorts: 'year,-',
        reopened: 'Night Signal/5/Night Signal:year,Night Signal:-',
        unknown: 'Movie|size|true',
        cleaned: '#/configurationpage?name=Inventory&mediaType=Series&search=Night+Signal&filters=' + JSON.stringify(linked),
    },
    toolbar: {
        names: 'Columns=Columns,Filters=Filters,Select=Select,Export=Export,Previous=Previous,Next=Next',
        pager: 'true/true/१ / ४/false',
        menu: 'open:invCsv,invOds,closed:invExportBtn,closed,closed,closed:ods:1',
        badge: '१|Filters (१)|Filters (१)',
        unbadged: 'false|Filters',
        pickable: 'true,true,false',
    },
    pick: {
        entered: 'true/none/shown/hidden/1/2/0 selected/true',
        one: '1 selected/true/true/false/none',
        page: '2 selected/true/false//Select all 7',
        all: 'All 7 selected/none',
        except: '6 selected',
        turned: '6 selected/true,true',
        back: 'true,false',
        groups: 'Collections:New collection,Classics,Rainy, Weekend|Playlists:New playlist,Road trip',
        fresh: 'true/Collection:/shown/true',
        existing: 'none/false',
        allBody: JSON.stringify({ Kind: 'Collection', Remove: false, Id: 'c1', Name: null, Ids: [], All: listing('Movie', '', [ids[1]]) }),
        done: 'Added 5 items to "Classics". 1 item cannot be in it./false/false/0/1',
        escaped: 'true',
        reopened: 'Collection:/',
        blank: '0',
        dotted: '0/A name cannot start with a dot.',
        retyped: '',
        switched: '',
        tickedBody: JSON.stringify({ Kind: 'Playlist', Remove: false, Id: null, Name: 'Rock $& Mix', Ids: [ids[0], ids[1]], All: null }),
        toast: 'Added 5 items to "Rock $& Mix". 3 items cannot be in it.',
        already: 'Everything is already in "Classics".',
        unfit: 'None of the selected items can go into a playlist./1 selected',
        leaving: 'false:0:none,false:0:invPickBtn,true,false:invPickBtn,0 selected,false',
    },
    scope: {
        whole: '7 selected/none',
        range: '4 selected/0111100',
        unranged: '1 selected/0100000',
        searched: 'All 7 selected/0 selected/true',
        across: '3 selected/5 selected/' + ids[0] + '/Night',
        later: 'All 4 selected/5 selected/1 selected/true',
        failed: 'Could not load the inventory./1 selected/0/true/true',
        loading: '6 selected',
        unlisted: '5 selected/1 selected/All 4 selected',
        switched: 'true/false',
        again: '5 selected/All 4 selected',
        returned: 'false/Series',
        linked: 'MusicAlbum/0 selected/false',
    },
    cuts: {
        named: 'Select Blue Harbour (2021),Select cut',
        items: '2 items/1 / 1/true/1 / 2/Select all 2',
        version: '1 selected/1110,0 selected/0000',
        all: '6 selected/0001,All 7 selected/1111',
        found: '1 selected/1110,2 selected/1111,All 2 selected/11,0 selected/00/true,1 selected/111000',
        focus: 'true',
    },
    remove: {
        nothing: 'None of the selected items is in a collection or playlist./false',
        groups: 'Collections:Classics/none',
        body: JSON.stringify({ Kind: 'Collection', Remove: true, Id: 'c1', Name: null, Ids: [ids[1], ids[0]], All: null }),
        toast: 'Removed 1 item from "Classics".',
        held: JSON.stringify({ Ids: [], All: listing('Movie', '', []) }),
        playlists: 'Collections:Classics|Playlists:Road trip',
        unlisted: JSON.stringify({ Kind: 'Playlist', Remove: true, Id: 'p1', Name: null, Ids: [], All: listing('Movie', '', []) })
            + '/Removed 1 item from "Road trip".',
        books: 'Collections:New collection,Classics,Rainy, Weekend',
        failed: 'Could not change the collection or playlist./false/true/1 selected/0',
        unfit: 'None of the selected items can go into a collection./false/1 selected',
        kept: 'Could not change the collection or playlist.',
    },
    late: {
        order: 'true',
        unticked: 'false/1 selected',
        searched: 'false/0 selected',
        typed: 'Inventory/Items=Night,Inventory/Targets/true',
        sending: 'true/true/true/true/true',
        sent: 'false/false/false',
        loading: ':Select all 7/none',
        loaded: ':Select all 7',
        left: '0',
    },
    pages: {
        header: '5 selected/false,false',
        others: 'true,true',
        last: '0 selected',
        again: '1 selected//Select all 7',
        emptied: '0 selected/',
    },
    dialog: {
        left: 'true/false',
        once: '1/1/invAddTo',
        idle: '0/true,0/false',
        quiet: '0',
        dropped: '0 selected/0',
        filtered: JSON.stringify([{ column: 'name', op: 'contains', value: 'a' }]),
    },
    overcount: {
        all: 'All 7 selected',
        body: JSON.stringify({ Kind: 'Collection', Remove: false, Id: 'c1', Name: null, Ids: [], All: listing('Movie', '', []) }),
    },
    nested: {
        opened: '0x,1x,1x,0x',
        inner: 'true/true',
        child: '1 selected/true',
        kept: '8 selected',
        keptBody: JSON.stringify({ Kind: 'Collection', Remove: false, Id: 'c1', Name: null, Ids: [ids[0] + '-1'], All: listing('Movie', '', []) }),
        boxed: '0x,1x,1x,0x,1x,1x',
        walks: '0:21,0:21',
        sorted: 'All 7 selected',
        listedBody: JSON.stringify({ Kind: 'Collection', Remove: false, Id: 'c1', Name: null, Ids: [],
            All: listing('Child', JSON.stringify([{ column: 'name', op: 'contains', value: 'a' }]), [], 'size') }),
        dropped: 'All 7 selected:0 selected,All 7 selected:0 selected',
        relisting: '/none',
    },
};

const answers = { one: itemFiles[1], exact: itemFiles[2] };
for (const [mode, expected] of Object.entries(wanted)) {
    const report = await render(read(answers[mode] ?? itemFiles[0]), mode);
    for (const [key, value] of Object.entries(expected)) {
        if (String(report[key]) !== value) {
            process.exitCode = 1;
            console.error(`${mode}.${key}: expected '${value}', got '${report[key]}'`);
        }
    }
}
