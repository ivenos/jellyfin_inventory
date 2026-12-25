# API

- Base path `/Inventory`, with an administrator token.
- An API key has no user: Playlists, Last played, Plays and Fully played stay empty, and it changes no playlist.
- `mediaType` names a tab, `level` a level in it. Default: the level the tab is named after.
- For `AudioBook` that level is its files. The books are `Folder`.
- Media types, levels and column keys come from `Schema`.

| Endpoint | Parameters | Returns |
| --- | --- | --- |
| `GET Schema` | `culture` | Media types with their levels, how far each opens and what their rows can go into; columns with their media types, operators and, for quality, classes in order; page size; most conditions `filters` may carry; interface strings and their culture |
| `GET Items` | `mediaType`, `level`, `parentIds`, `columnLevel`, `search`, `filters`, `sortBy`, `descending`, `startIndex`, `limit`, `culture` | One page of at most 10000 rows, their columns, the total count, how many items that is with a film and its versions as one, size and runtime; with `parentIds` all children, unpaged |
| `GET Export` | `mediaType`, `level`, `columnLevel`, `format`, `search`, `filters`, `sortBy`, `descending`, `culture` | Every matching row as `csv` or `ods`, less those a match above already covers |
| `POST Columns` | `level`, column keys as a JSON array in the body | The stored selection |
| `POST Expand` | `mediaType`, `level` | The stored level |
| `POST PageSize` | `size` | The stored rows per page |
| `GET Targets` | | The collections, less those that are folders in a library, and the playlists the user owns or may edit, with id and name |
| `POST Targets` | The change as a JSON object in the body | The target, how many entries it gained or lost, how many items could not go in |
| `POST Targets/Held` | The `Ids` and `All` of `POST Targets`, in the body | Collections holding any of the items, the user's playlists holding what they play |
| `POST Targets/Listed` | The `Ids` and `All` of `POST Targets`, in the body | Those of the `Ids` that `All` holds, on any page, whatever `Except` says |

## Filters

- `filters` is a JSON array of up to 20 conditions, all must hold: `[{"column":"height","op":"ge","value":1080}]`.
- `op` is one the column lists in `Schema`: `eq`, `ne`, `ge`, `le`, `contains`, `notContains`, `empty`, `notEmpty`.
- `empty` and `notEmpty` take no `value`.
- Values are in the unit `Items` answers in: bytes, bytes per hour, seconds, bits per second.
- Dates as `yyyy-MM-dd`, truth values as `true` or `false`.
- A quality is one of the classes in `Schema`, compared by its place there.
- In a `List` column, `eq` and `ne` check each value on its own.
- On a language, `value` is a code, a regional tag, or the English or native name, such as `de`, `de-DE`, `German` or `Deutsch` for `deu`.
- `contains` and `notContains` ignore accents, `eq` and `ne` don't.
- An empty cell meets only `ne`, `notContains` and `empty`.
- A Mixed cell meets no condition.
- A quality such as 720p+ meets `notEmpty`, and `ge` up to its lowest class.

## Search and export

- Every row carries its `name`, whether or not that column is chosen.
- `search` matches part of a name, series, path, artist, author or narrator, whatever the case and accents.
- On the outermost level it reaches every level of the tab.
- A row it finds below the top level names its show, album or book in `Within`, unless its own name starts with it, whatever the punctuation.
- With `parentIds`, `level` is the one directly below those ids, such as `Season` for a series.
- A version names the film or episode it belongs to in `VersionOf`.
- `Export` then leaves out a row whose series, season, album or book matched too.
- Level `Version` lists every file of a tab: an item in one file once, one in several once per version.
- A version is named after its item plus what its file name adds.
- A `csv` names the unit in its header and takes its separators from `culture`. An `ods` types its cells.
- The page address takes `mediaType`, `search`, `filters`, `sortBy` and `descending`.
- A condition on a column the tab cannot fill stays in the address but is not sent.

## Collections and playlists

- `POST Targets` takes `Kind` (`Collection` or `Playlist`), `Remove` (`true` or `false`) and the item ids in `Ids`.
- Plus the `Id` of an existing target or, when adding, the `Name` of a new one.
- A name cannot start with a dot or hold a character Jellyfin cannot save.
- A new collection with the name or folder name of an existing one goes into that one, unless that is a folder in a library.
- A new target none of the items can go into is refused with 422, and so is an `All` that finds no row.
- `All` adds every row of a listing. It is an object with `MediaType`, `Level`, `Search` and `Filters`, the last as a string like the query's: `{"MediaType":"Movie","Filters":"[{\"column\":\"height\",\"op\":\"ge\",\"value\":1080}]"}`.
- `SortBy` and `Descending` in `All` are the order a playlist takes the rows in, else that of their names.
- Ids in `Except` leave out only themselves, and a film with its versions. There and in `Targets/Listed`, a version goes by its `VersionOf`.
- `All` leaves out a row whose series, season, album or book matched too.
- A version goes in and out as the item it belongs to, and a show in several folders of a library as the one Jellyfin merges it into.
- A collection holds what is picked.
- A playlist holds the episodes, tracks or files of a picked series, album or audiobook, in the order of their tab, each once, less those in `Except`.
- Tracks and photos go into no collection, photos and e-books into no playlist.
