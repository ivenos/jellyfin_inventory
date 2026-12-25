// Answers the requests of the configuration page from recorded data, the way InventoryController
// and InventoryService.Query answer them on a server.

const MAX_PAGE_SIZE = 10000;
const SEARCHED = ['name', 'series', 'path', 'artists', 'authors', 'narrators'];
const LISTED = ['artists', 'authors', 'narrators'];
const LANGUAGES = ['audioLanguages', 'subtitleLanguages'];
const FORMATS = { csv: 'text/csv; charset=utf-8', ods: 'application/vnd.oasis.opendocument.spreadsheet' };
const FILE_NAMES = { Folder: 'audiobook', AudioBook: 'audiobook-files' };
const VERSION = 'Version';
const GUID = /^[0-9a-f]{32}$|^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;
const KINDS = ['Collection', 'Playlist'];
const TARGETS = { Photo: [], Audio: ['Playlist'], Book: ['Collection'] };
const COLUMNS = { Collection: 'collections', Playlist: 'playlists' };
const INVALID_PATH_CHARACTERS = /["<>|:*?\\/\x00-\x1f]/g;
const natural = new Intl.Collator('en', { numeric: true }).compare;
const caseless = new Intl.Collator('en', { numeric: true, sensitivity: 'accent' }).compare;

class BadRequest extends Error { status = 400; }
class NotFound extends Error { status = 404; }
class Unprocessable extends Error { status = 422; }

// Ordinal and case-insensitive, as the server compares: one code unit at a time, and .NET maps no
// letter outside ASCII onto one inside it, as JavaScript does with the dotless i.
function fold(text) {
    return Array.from(String(text).normalize(), (char) => {
        const upper = char.toUpperCase();
        return upper.length === char.length && (char < '\x80' || upper >= '\x80') ? upper : char;
    }).join('');
}

function plain(text) {
    return fold(String(text).normalize('NFD').replace(/[\u0300-\u036f]/g, ''));
}

function itemOf(row) {
    return row.Level === VERSION ? row.ParentId : row.Id;
}

function round(number) {
    return Math.round(number * 1000) / 1000;
}

function same(a, b) {
    return String(a).toLowerCase() === String(b).toLowerCase();
}

function validFilename(name) {
    return String(name).replace(INVALID_PATH_CHARACTERS, ' ');
}

function holds(row, kind) {
    return (TARGETS[row.Level] ?? KINDS).includes(kind);
}

function listed(names) {
    const seen = new Set();
    return names.filter((name) => name.trim() !== '').sort(natural)
        .filter((name) => !seen.has(name.toLowerCase()) && seen.add(name.toLowerCase()));
}

function brief(target) {
    return { Id: target.Id, Name: target.Name };
}

export function createBackend(data) {
    const cultures = Object.keys(data.Schemas);
    const chosen = { columns: {}, pageSize: null, expanded: {} };
    const levels = Object.values(data.Tabs).flatMap((tab) => tab.Levels);

    const tabs = Object.fromEntries(Object.entries(data.Tabs).map(([type, tab]) => {
        const rows = tab.Rows.map((row, index) => ({ ...row, Values: { ...row.Values }, index }));
        // The version an item plays by default goes by the item's id.
        const byId = new Map(rows.filter((row) => row.Level !== VERSION).map((row) => [row.Id, row]));
        const items = tab.Levels.filter((level) => level !== VERSION);
        const leaf = items[items.length - 1];
        const position = (list) => {
            const at = new Array(rows.length).fill(rows.length);
            list.forEach((index, place) => { at[index] = place; });
            return at;
        };

        const below = new Map();
        for (const row of rows.filter((known) => known.Level === leaf)) {
            for (let parent = byId.get(row.ParentId); parent; parent = byId.get(parent.ParentId)) {
                (below.get(parent.Id) ?? below.set(parent.Id, []).get(parent.Id)).push(row);
            }
        }

        // Sorted by a column no row has a value in, the rows stay in the order the server holds them in.
        const blank = Object.keys(tab.Order).find((key) => rows.every((row) => !(key in row.Values) && !row.Mixed.includes(key)));

        return [type, {
            levels: tab.Levels,
            leaf,
            rows,
            versionOf: new Map(rows.filter((row) => row.Level === VERSION).map((row) => [row.Id, row.ParentId])),
            versions: rows.filter((row) => row.Level === VERSION)
                .reduce((map, row) => map.set(row.ParentId, [...(map.get(row.ParentId) ?? []), row]), new Map()),
            byId,
            below,
            position,
            raw: position(blank ? tab.Order[blank][0] : rows.map((row) => row.index)),
            top: tab.Top.map((index) => rows[index]),
            natural: Object.fromEntries(Object.entries(tab.Natural).map(([level, list]) => [level, position(list)])),
            rank: Object.fromEntries(Object.entries(tab.Order).map(([key, both]) => [key, both.map(position)])),
        }];
    }));

    const found = new Map(Object.values(tabs).flatMap((tab) => tab.rows.filter((row) => row.Level !== VERSION).map((row) => [row.Id, { tab, row }])));
    const targets = Object.fromEntries(KINDS.map((kind) => [kind,
        data.Targets[`${kind}s`].map((target) => ({ ...brief(target), held: new Set() }))]));
    let made = 0;

    for (const { tab, row } of found.values()) {
        const holding = (kind) => targets[kind].filter((target) => String(row.Values[COLUMNS[kind]] ?? '').split(', ').includes(target.Name));
        holding('Collection').forEach((target) => target.held.add(row.Id));
        if (row.Level === tab.leaf) { holding('Playlist').forEach((target) => target.held.add(row.Id)); }
    }

    function resolve(culture) {
        const wanted = String(culture ?? '');
        return cultures.find((known) => same(known, wanted))
            ?? cultures.find((known) => same(known, wanted.split('-')[0]))
            ?? 'en';
    }

    function level(name) {
        return levels.find((known) => same(known, name)) ?? null;
    }

    function column(schema, key) {
        return schema.Columns.find((known) => same(known.Key, key)) ?? null;
    }

    function quality(definition, name) {
        const at = definition.Values.findIndex((known) => same(known, name)
            || (known.endsWith('p') && same(known.slice(0, -1) + 'i', name)));
        return at < 0 ? null : at;
    }

    // Mirrors Languages on the server, over the cultures it listed and the names it ships.
    function kept(culture) {
        const tag = culture.TwoLetterISOLanguageName;
        return tag.includes('-') ? tag : culture.ThreeLetterISOLanguageNames.find((code) => fold(code) !== fold(tag)) ?? null;
    }

    const named = new Map();
    function addName(spelled, code) {
        const key = fold(spelled);
        named.set(key, named.has(key) && (named.get(key) === null || fold(named.get(key)) !== fold(code)) ? null : code);
    }
    for (const culture of data.Cultures.filter((known) => !known.TwoLetterISOLanguageName.includes('-') && kept(known) !== null)) {
        culture.DisplayName.split(';').map((part) => part.trim()).filter(Boolean).forEach((part) => addName(part, kept(culture)));
    }
    Object.entries(data.LanguageNames).forEach(([code, names]) => names.forEach((spelled) => addName(spelled, code)));

    function language(text) {
        for (let spelled = text; ; spelled = spelled.slice(0, spelled.lastIndexOf('-'))) {
            const wanted = fold(spelled);
            if (wanted === 'GA') { return 'gle'; }
            const culture = spelled === '' ? null : data.Cultures.find((known) => [known.DisplayName, known.Name, ...known.ThreeLetterISOLanguageNames, known.TwoLetterISOLanguageName]
                .some((name) => fold(name) === wanted));
            const code = (culture ? kept(culture) : null) ?? named.get(wanted);
            if (code) { return code; }
            if (!spelled.includes('-')) { return text; }
        }
    }

    function readFilter(schema, entry) {
        const text = (property) => {
            const found = entry?.[property];
            return ['string', 'number', 'boolean'].includes(typeof found) ? String(found) : null;
        };
        const definition = column(schema, text('column'));
        if (!definition) { throw new BadRequest(`'${text('column')}' is not a column.`); }

        const op = text('op');
        if (!definition.Operators.includes(op)) {
            throw new BadRequest(`'${op}' is not an operator for '${definition.Key}'.`);
        }

        if (op === 'empty' || op === 'notEmpty') { return { definition, op, value: null }; }

        const raw = text('value');
        let value = null;
        if (raw !== null) {
            if (definition.Format === 'Text') {
                value = raw === '' ? null : op === 'contains' || op === 'notContains' ? plain(raw) : fold(raw);
            } else if (definition.Format === 'Boolean') {
                value = /^\s*true\s*$/i.test(raw) ? true : /^\s*false\s*$/i.test(raw) ? false : null;
            } else if (definition.Format === 'Date') {
                const day = /^\d{4}-\d{2}-\d{2}$/.test(raw) ? new Date(raw + 'T00:00:00Z') : null;
                value = day && !Number.isNaN(day.getTime()) && day.toISOString().startsWith(raw) ? raw : null;
            } else if (definition.Format === 'Quality') {
                value = quality(definition, raw);
            } else {
                const number = /^\s*[+-]?(\d+\.?\d*|\.\d+)(e[+-]?\d+)?\s*$/i.test(raw) ? Number(raw) : NaN;
                value = Number.isFinite(number) ? number : null;
            }
        }

        if (value === null) { throw new BadRequest(`'${raw}' is not a value for '${definition.Key}'.`); }
        return { definition, op, value, spoken: LANGUAGES.includes(definition.Key) ? fold(language(raw)) : null };
    }

    function readFilters(schema, json) {
        if (json === undefined || json === null || String(json).trim() === '') { return []; }

        let entries;
        try { entries = JSON.parse(json); } catch { throw new BadRequest('filters is not valid JSON.'); }
        if (!Array.isArray(entries) || entries.length > schema.MaxFilters) {
            throw new BadRequest(`filters has to be a JSON array of at most ${schema.MaxFilters} conditions.`);
        }

        return entries.map((entry) => readFilter(schema, entry));
    }

    function compare(filter, cell) {
        switch (filter.definition.Format) {
            case 'Text': return fold(cell) === filter.value ? 0 : 1;
            case 'Boolean': return typeof cell === 'boolean' ? Number(cell) - Number(filter.value) : -1;
            case 'Date': return String(cell).slice(0, 10).localeCompare(filter.value);
            case 'Quality': {
                const held = quality(filter.definition, cell);
                return held === null ? -1 : held - filter.value;
            }
            default: return round(Number(cell)) - round(filter.value);
        }
    }

    // A name the page made can hold the comma the cell joins its names with.
    function names(filter, cell, row) {
        return row.Names?.[filter.definition.Key] ?? String(cell).split(', ');
    }

    function speaks(filter, cell, row) {
        return names(filter, cell, row).some((part) => fold(part) === filter.spoken);
    }

    function contains(filter, cell, row) {
        return plain(cell).includes(filter.value) || (filter.spoken !== null && speaks(filter, cell, row));
    }

    function equal(filter, cell, row) {
        if (filter.spoken !== null) { return speaks(filter, cell, row); }
        return filter.definition.List
            ? names(filter, cell, row).some((part) => compare(filter, part) === 0)
            : compare(filter, cell) === 0;
    }

    function meets(row, filter) {
        const key = filter.definition.Key;
        if (row.Mixed.includes(key)) { return false; }

        const cell = row.Values[key];
        const blank = cell === null || cell === undefined || cell === '';
        if (filter.op === 'empty' || filter.op === 'notEmpty') { return blank === (filter.op === 'empty'); }
        if (blank) { return filter.op === 'ne' || filter.op === 'notContains'; }
        if (filter.definition.Format === 'Quality' && String(cell).endsWith('+')) {
            return filter.op === 'ge' && compare(filter, String(cell).slice(0, -1)) >= 0;
        }

        switch (filter.op) {
            case 'contains': return contains(filter, cell, row);
            case 'notContains': return !contains(filter, cell, row);
            case 'eq': return equal(filter, cell, row);
            case 'ne': return !equal(filter, cell, row);
            case 'ge': return compare(filter, cell) >= 0;
            default: return compare(filter, cell) <= 0;
        }
    }

    // Jellyfin gives an item kept in several versions the path of the one it plays by default.
    // The server searches each person on their own.
    function matches(tab, row, search) {
        const holds = (values, key) => typeof values[key] === 'string'
            && (LISTED.includes(key) ? values[key].split(', ') : [values[key]]).some((text) => plain(text).includes(search));
        const versions = row.Level === tab.leaf ? tab.versions.get(row.Id) : undefined;
        return SEARCHED.some((key) => (key === 'path' && versions ? versions.every((version) => holds(version.Values, key)) : holds(row.Values, key)));
    }

    function covered(tab, row, present) {
        for (let parent = tab.byId.get(row.ParentId); parent; parent = tab.byId.get(parent.ParentId)) {
            if (present.has(parent.Id)) { return true; }
        }

        return false;
    }

    function describe(schema, keys) {
        return keys.map((key) => column(schema, key));
    }

    function selected(schema, selection) {
        return (chosen.columns[selection] ?? data.Defaults[selection]).filter((key) => column(schema, key));
    }

    function schema(params) {
        const answer = structuredClone(data.Schemas[resolve(params.culture)]);
        answer.PageSize = chosen.pageSize ?? answer.PageSize;
        answer.MediaTypes.forEach((type) => {
            if (type.MediaType in chosen.expanded) { type.ExpandedTo = chosen.expanded[type.MediaType]; }
        });
        return answer;
    }

    function opens(text, name) {
        const letters = (words) => words.replace(/[^\p{L}\p{Nd}]/gu, '');
        return letters(name) ? letters(text).startsWith(letters(name)) : text.startsWith(name);
    }

    function shown(known, keys, row, tab) {
        const answer = {
            Id: row.Id,
            ParentId: row.ParentId,
            Expandable: row.Expandable,
            Values: Object.fromEntries([...new Set([...keys, 'name'])].map((key) => [
                key, row.Mixed.includes(key) ? known.Strings.Mixed : row.Values[key]])),
        };
        let top = null;
        for (let parent = tab?.byId.get(row.ParentId); parent; parent = tab.byId.get(parent.ParentId)) { top = parent; }
        if (top && top.Id !== row.Id && tab.levels.length > 1 && !opens(String(row.Values.name), top.Values.name)) { answer.Within = top.Values.name; }
        if (row.Level === VERSION) { answer.VersionOf = row.ParentId; }
        return answer;
    }

    function list(params, topmost, except) {
        const known = data.Schemas[resolve(params.culture)];
        const type = Object.keys(tabs).find((name) => same(name, params.mediaType));
        const tab = tabs[type];
        const kind = tab && (params.level ? tab.levels.find((name) => same(name, params.level)) : tab.levels.find((name) => same(name, type)));
        if (!kind) { throw new BadRequest(`Unknown media type '${params.mediaType}' or level '${params.level}'.`); }

        const selection = level(params.columnLevel || kind);
        if (!selection) { throw new BadRequest(`'${params.columnLevel}' is not a level.`); }

        const sortBy = params.sortBy ? column(known, params.sortBy)?.Key : null;
        if (params.sortBy && !sortBy) { throw new BadRequest(`'${params.sortBy}' is not a column.`); }

        const filters = readFilters(known, params.filters);
        const keys = selected(known, selection);
        const parents = params.parentIds === undefined || params.parentIds === null
            ? null
            : new Set(String(params.parentIds).split(',').map((id) => id.trim()).filter(Boolean));
        if (parents && (parents.size === 0 || [...parents].some((id) => !GUID.test(id)))) {
            throw new BadRequest('parentIds has to be a comma separated list of item ids.');
        }

        const search = String(params.search ?? '').normalize();
        const searching = search.trim() !== '';
        const needle = plain(search);
        const spanning = searching && !parents && kind === tab.levels[0];

        let rows;
        if (spanning) {
            rows = tab.rows.filter((row) => matches(tab, row, needle) && filters.every((filter) => meets(row, filter)));
        } else {
            if (parents) {
                rows = tab.rows.filter((row) => row.Level === kind && parents.has(row.ParentId));
            } else if (kind === VERSION) {
                rows = [...tab.rows.filter((row) => row.Level === tab.leaf && !row.Expandable), ...tab.rows.filter((row) => row.Level === VERSION)];
            } else {
                rows = kind === tab.levels[0] ? tab.top : tab.rows.filter((row) => row.Level === kind);
            }

            if (searching) { rows = rows.filter((row) => matches(tab, row, needle)); }
            rows = rows.filter((row) => filters.every((filter) => meets(row, filter)));
        }

        if (except) { rows = rows.filter((row) => !except.has(itemOf(row))); }

        let counted = rows;
        if (spanning && rows.length > 1) {
            const present = new Set(rows.filter((row) => row.Id !== row.ParentId).map((row) => row.Id));
            counted = rows.filter((row) => !covered(tab, row, present));
        }

        if (topmost) { rows = counted; }

        const sortKey = sortBy ?? (parents ? null : keys[0]);
        const place = sortKey
            ? tab.rank[sortKey][String(params.descending) === 'true' ? 1 : 0]
            : tab.natural[kind];
        const sorted = place ? [...rows].sort((a, b) => place[a.index] - place[b.index]) : rows;

        return { known, tab, kind, keys, parents, spanning, rows, counted, sorted };
    }

    function items(params) {
        const { known, tab, keys, parents, spanning, rows, counted, sorted } = list(params, false);
        const start = parents ? 0 : Math.max(0, Number(params.startIndex) || 0);
        const size = Number(params.limit) || chosen.pageSize || known.PageSize;
        const limit = parents ? sorted.length : Math.min(Math.max(size, 1), MAX_PAGE_SIZE);
        const seen = new Set();
        const films = counted.filter((row) => !seen.has(itemOf(row)) && seen.add(itemOf(row)));

        return {
            Rows: sorted.slice(start, start + limit).map((row) => shown(known, keys, row, spanning ? tab : null)),
            TotalCount: rows.length,
            TotalItems: new Set(rows.map(itemOf)).size,
            TotalSize: counted.reduce((sum, row) => sum + (row.Values.size ?? 0), 0),
            TotalDuration: round(films.reduce((sum, row) => sum + (row.Values.duration ?? 0), 0)),
            Columns: describe(known, keys),
        };
    }

    function exported(params) {
        const format = Object.keys(FORMATS).find((name) => same(name, params.format));
        if (!format) { throw new BadRequest(`Unknown format '${params.format}'.`); }

        const { known, tab, kind, keys, sorted } = list({ ...params, parentIds: undefined }, true);
        return {
            Format: format,
            FileName: `inventory-${kind === VERSION ? `${tab.leaf.toLowerCase()}-versions` : FILE_NAMES[kind] ?? kind.toLowerCase()}.${format}`,
            ContentType: FORMATS[format],
            Culture: params.culture,
            SheetName: known.Strings[`level.${kind}`],
            Yes: known.Strings.Yes,
            No: known.Strings.No,
            Columns: describe(known, keys),
            Rows: sorted.map((row) => shown(known, keys, row)),
        };
    }

    function setColumns(params, body) {
        const known = data.Schemas.en;
        const selection = level(params.level);
        if (!selection) { throw new BadRequest(`'${params.level}' is not a level.`); }

        const keys = [...new Set((Array.isArray(body) ? body : [])
            .map((key) => column(known, key)?.Key).filter(Boolean))];
        if (keys.length === 0) { throw new BadRequest('No known column was given.'); }

        chosen.columns[selection] = keys;
        return { Level: selection, Columns: keys };
    }

    function setPageSize(params) {
        const size = Number(params.size);
        if (!Number.isInteger(size) || size < 1 || size > MAX_PAGE_SIZE) {
            throw new BadRequest(`A page holds between 1 and ${MAX_PAGE_SIZE} rows.`);
        }

        chosen.pageSize = size;
        return { PageSize: size };
    }

    function setExpand(params) {
        const type = Object.keys(tabs).find((name) => same(name, params.mediaType));
        const kind = type && tabs[type].levels.find((name) => same(name, params.level));
        if (!kind) { throw new BadRequest(`'${params.level}' is not a level of '${params.mediaType}'.`); }

        chosen.expanded[type] = kind;
        return { MediaType: type, Level: kind };
    }

    function refresh(kind) {
        const key = COLUMNS[kind];
        const names = (row) => targets[kind].filter((target) => target.held.has(row.Id)).map((target) => target.Name);

        for (const tab of Object.values(tabs)) {
            for (const row of tab.rows) {
                const item = row.Level === VERSION ? tab.byId.get(row.ParentId) : row;
                const parts = listed(kind === 'Playlist' && row.Level !== tab.leaf && row.Level !== VERSION
                    ? (tab.below.get(row.Id) ?? []).flatMap(names)
                    : names(item));
                row.Values[key] = parts.length > 0 ? parts.join(', ') : undefined;
                row.Names = { ...row.Names, [key]: parts };
            }

            tab.rank[key] = [1, -1].map((sign) => tab.position([...tab.rows].sort((a, b) => {
                const [x, y] = [a.Values[key], b.Values[key]];
                return (x === undefined) - (y === undefined)
                    || (x === undefined ? 0 : sign * caseless(x, y))
                    || tab.raw[a.index] - tab.raw[b.index];
            }).map((row) => row.index)));
        }
    }

    function identify(list, what) {
        if (list === undefined || list === null) { return []; }
        if (!Array.isArray(list) || list.some((id) => !GUID.test(id))) { throw new BadRequest(`${what} has to be a list of item ids.`); }
        return list.map((id) => id.replaceAll('-', '').toLowerCase());
    }

    function listing(all, topmost, except) {
        const { rows } = list({ mediaType: all.MediaType ?? '', level: all.Level, search: all.Search, filters: all.Filters, sortBy: all.SortBy, descending: all.Descending }, topmost, except);
        return rows.map(itemOf);
    }

    function pick(body) {
        const ids = identify(body.Ids, 'Ids');
        const except = new Set(identify(body.All?.Except, 'Except'));
        if (body.All) { ids.push(...listing(body.All, true, except)); }

        if (ids.length === 0) { throw body.All ? new Unprocessable('The listing holds no item.') : new BadRequest('No item was given.'); }
        const owner = (id) => (found.has(id) ? id : Object.values(tabs).map((tab) => tab.versionOf.get(id)).find(Boolean) ?? id);
        const wanted = [...new Set(ids.map(owner))];
        return { asked: wanted.length, picked: wanted.map((id) => found.get(id)).filter(Boolean), except };
    }

    function playable({ tab, row }, except) {
        return (row.Level === tab.leaf ? [row] : tab.below.get(row.Id) ?? [])
            .filter((entry) => holds(entry, 'Playlist') && (entry === row || !except.has(entry.Id))).map((entry) => entry.Id);
    }

    function create(kind, name) {
        const target = { Id: String(++made).padStart(32, '0'), Name: name, held: new Set() };
        targets[kind].push(target);
        targets[kind].sort((a, b) => natural(a.Name, b.Name));
        return target;
    }

    function move(kind, remove, target, ids, skipped) {
        const moved = ids.filter((id) => target.held.has(id) === remove);
        moved.forEach((id) => (remove ? target.held.delete(id) : target.held.add(id)));
        if (moved.length > 0) { refresh(kind); }
        return { ...brief(target), Count: moved.length, Skipped: skipped };
    }

    function collect(remove, target, name, picked, asked) {
        const holdable = picked.filter(({ row }) => holds(row, 'Collection')).map(({ row }) => row.Id);
        target ??= targets.Collection.find((known) => same(validFilename(known.Name), validFilename(name)));
        if (!target && holdable.length === 0) { throw new Unprocessable('None of the items can go into a collection.'); }
        target ??= create('Collection', name);
        const ids = remove ? picked.map(({ row }) => row.Id).filter((id) => target.held.has(id)) : holdable;
        return move('Collection', remove, target, ids, asked - new Set([...holdable, ...ids]).size);
    }

    function play(remove, target, name, picked, asked, except) {
        let skipped = asked - picked.length;
        const entries = [];
        for (const item of picked) {
            const plays = playable(item, except);
            skipped += plays.length === 0 ? 1 : 0;
            entries.push(...plays);
        }

        const fresh = [...new Set(entries)];
        if (!target && fresh.length === 0) { throw new Unprocessable('None of the items can go into a playlist.'); }
        return move('Playlist', remove, target ?? create('Playlist', name), fresh, skipped);
    }

    function setTargets(params, body) {
        const kind = KINDS.find((known) => same(known, body?.Kind));
        if (!kind) { throw new BadRequest(`Unknown kind '${body?.Kind}'.`); }

        const name = typeof body.Name === 'string' ? body.Name.trim() : null;
        const id = body.Id === undefined || body.Id === null ? null : identify([body.Id], 'Id')[0];
        if ((id === null) === (name === null) || (body.Remove && name !== null)) {
            throw new BadRequest('Give either the id of a target or, when adding, the name of a new one.');
        }

        if (name === '') { throw new BadRequest('A new target needs a name.'); }
        if (name?.startsWith('.')) { throw new BadRequest('A name cannot start with a dot.'); }
        if (/[\u0000-\u0008\u000b\u000c\u000e-\u001f\ufffe\uffff]/.test(name ?? '')) { throw new BadRequest('A name cannot hold a character Jellyfin cannot save.'); }

        const target = id === null ? null : targets[kind].find((known) => known.Id === id);
        if (id !== null && !target) { throw new NotFound(`No ${kind} has the id ${id}.`); }

        const { asked, picked, except } = pick(body);
        return (kind === 'Playlist' ? play : collect)(Boolean(body.Remove), target, name, picked, asked, except);
    }

    function offered() {
        return { Collections: targets.Collection.map(brief), Playlists: targets.Playlist.map(brief) };
    }

    function holders(params, body) {
        const { picked, except } = pick(body ?? {});
        const ids = new Set(picked.map(({ row }) => row.Id));
        const played = new Set(picked.flatMap((item) => playable(item, except)));
        const holding = (kind, wanted) => targets[kind].filter((target) => [...target.held].some((id) => wanted.has(id))).map(brief);
        return { Collections: holding('Collection', ids), Playlists: holding('Playlist', played) };
    }

    function within(params, body) {
        const ids = new Set(identify(body?.Ids, 'Ids'));
        if (!body?.All) { throw new BadRequest('No listing was given.'); }
        const rows = new Set(listing(body.All, false));
        return [...ids].filter((id) => rows.has(id));
    }

    const routes = {
        'GET Schema': schema,
        'GET Items': items,
        'GET Export': exported,
        'GET Targets': offered,
        'POST Columns': setColumns,
        'POST PageSize': setPageSize,
        'POST Expand': setExpand,
        'POST Targets': setTargets,
        'POST Targets/Held': holders,
        'POST Targets/Listed': within,
    };

    return {
        // Rejects where the server would refuse, with its status, so the page takes the same path.
        request(method, path, params, body) {
            const route = routes[`${method} ${path}`];
            try {
                if (!route) { throw new BadRequest(`${method} ${path} is not part of the demo.`); }
                return Promise.resolve(route(params ?? {}, body));
            } catch (error) {
                return Promise.reject(error);
            }
        },
    };
}
