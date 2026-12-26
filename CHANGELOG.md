# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.5.0] - 2026-12-26

### Changed

- A show kept in several folders of a library, such as on two drives, is one row when Jellyfin merges it, and so are its seasons.
- Audio and subtitle languages spelled differently, such as ger, de, de-DE, German and Deutsch, count as one language.
- The search and the contains filters ignore accents, so Amelie finds Amélie.
- Select all keeps the rows ticked in an earlier search.
- Selecting a version of a film selects the film.
- A playlist takes the rows of Select all in the order the table is sorted by.
- Dates follow the date time locale in Jellyfin's display settings.
- The API answers 422 to an `All` that finds no row. A row in `Items` always carries its `name`.

### Fixed

- An audiobook folder such as Disc １, with a full-width digit, stopped the whole page from loading.
- An album in folders such as CD1 and CD2 whose files name no disc opened with the tracks of its discs mixed.
- A show added to a playlist while Jellyfin still scans it went in without some of its episodes.
- A renamed library kept its old name in the table until the next scan.
- Authors, narrators and play counts could stay out of date after a scan.
- A table expanded to seasons, episodes or tracks jumped to another place after a column or selection change.
- Expanding a large library in Safari froze the page for several seconds.
- The export menu opened off the screen on small phones.
- Text typed into the search box while the page loads is kept.
- Versions with a label in square brackets, such as [1080p], lost the opening bracket, and those in parts kept the word Part in their name.
- Search results named after their show, such as Star Trek - Picard S01E01, no longer name it twice.
- The Spanish subtitle languages column uses the plural.
- Titles stand level with the rest of their row in tables with rows to expand.
- An export right after a column change has the new columns.
- An episode selected in the tree counted twice after Select all in a filtered table.
- The footer counted a film, and with a filter its runtime, once per version.
- On a phone, a tab opened after a swipe to the right started without its first column, the names.
- A search that failed to load dropped the selection.
- The expand level and the column list go back when their request fails.
- The selected tab, the export menu and the place a dragged column lands stand out in high contrast themes.
- Filters take numbers in the digits of any script, such as Arabic or Hindi, and in Indian grouping.
- Films in a [boxset] folder of a library disappeared from Jellyfin once the plugin added another film to that collection. It is no longer offered.
- A film removed from a collection could stay in it after two of its films were merged into versions.
- A film grouped with a version in another folder of the same library was listed and counted twice on Jellyfin 12.1 and later.
- The Playlists column and its filter left out every version of a film but the first.
- A version added to a film already played was listed as not played.
- The path column sorts films kept in several versions to the end, like every other column.
- Very long names without spaces wrap instead of stretching the table.
- Screen readers name each row by its title, whichever columns are shown.

### Added

- The plugin archive of each release carries a signed record of its build.
- The API has `Targets/Listed`, `TotalItems` and `VersionOf` in `Items`, and `SortBy` and `Descending` in `All`.

## [1.4.0] - 2026-11-20

### Changed

- **Breaking:** Filters on the HDR column need its new names, such as Dolby Vision (HDR10).
- Each tab only offers the columns it can fill ([#19]).
- An item in several versions shows Mixed where they differ.
- Quality shows the lowest with a plus, such as 720p+, instead of Mixed.
- Names sort by their sort title, and The Matrix sorts under M.
- A .strm file no longer shows a size.
- Music and audiobook files show no subtitle count instead of zero.
- A filter on films or episodes also checks each of their versions.
- A filter a tab cannot use is dimmed there instead of emptying it.
- Search results below a show, album or book name it in front.
- The HDR column shows Dolby Vision, HDR10+ and the like instead of internal names.

### Fixed

- Filters with = or ≠ missed names with a comma in them.
- The first new collection could end up empty and scan every library.
- The page kept old visits in memory and slowed the dashboard down.
- The page numbers below the table follow the interface language.
- DVD and Blu-ray folders counted the files beside them in their size.
- A track or photo in a collection can be taken out again.
- One name with a broken character broke search and text filters.
- The French and Spanish Fully played columns use Jellyfin's word for played.
- A collection or playlist starting with a dot vanished, so such names are refused.
- A new collection took the details and pictures of a TMDb collection.
- Picking only items that cannot go in made an empty collection or playlist.
- An audiobook on two discs goes into a playlist in the order it is listed.
- On phones the arrow to the next page slipped onto a line of its own.
- A failed reload showed its error below a table still full of rows.
- Screen readers read out the arrow of each dropdown.

### Added

- The page address keeps the tab, search, filters and sort order ([#15]).
- A Duplicates column counts titles kept more than once.
- Films, episodes, music videos and videos in several versions open to them.
- A Versions level lists every file on its own.

## [1.3.0] - 2026-11-01

### Changed

- The buttons above and below the table are small icons, and CSV and ODS share one export button.

### Added

- Pick rows and add them to a collection or playlist, or take them out again ([#13]).
- Collections and Playlists columns.

## [1.2.0] - 2026-10-25

### Changed

- Filtering genres, people or languages with = or ≠ checks each value on its own.

### Fixed

- An mp4, m4v, mov or webm file showed a list of formats as its container.
- Names and other text sorted 10 ahead of 2.
- An audio .strm file took its size per hour from the size of the text file.
- A frame rate typed as 23.976 found nothing in languages with a decimal comma.
- A filter read a value such as 0,125 as 125.
- Right-to-left languages showed sizes, runtimes and paths in the wrong order.
- Clicking a column header while a tab loaded sorted it by a hidden column.
- After a first load that failed, buttons could be clicked but did nothing.
- Search and filters missed names with accents the way macOS stores them.
- The page title sat lower than on Jellyfin's own dashboard pages.
- In a narrow window the buttons wrapped one by one instead of together.

### Added

- A Genres column ([#12]).
- Artists, Authors and Narrators columns, with the artists shown for albums and tracks by default.
- An audiobook kept in several files is one row that opens to its files.
- Search also finds artists, authors and narrators.

## [1.1.0] - 2026-10-02

### Changed

- A CSV names the unit of sizes, runtimes and bitrates in its header ([#6]).
- An ODS shows runtimes as times, and sizes and bitrates with their unit ([#6]).
- A filter reads 48,000 as one number, not as 48.

### Fixed

- The sidebar entry could pick the wrong language when English came first.
- Books showed a runtime and a size per hour.
- A series with two notations of 23.976 fps showed a mixed frame rate.
- DVD and Blu-ray folders counted only their first file.
- A .strm file took its bitrate from the size of the text file.
- The table kept its scroll position after a page turn, sort, search or filter.
- A failed first load left an empty page or a disabled filter button.
- Quick changes to the rows per page or the expand level could be saved out of order.
- The spacing was off in right-to-left languages.

### Added

- A Quality column, from 144p to 8K, that sorts and filters by class ([#7]).
- `Schema` lists the quality classes in their order.
- A failed export or column save shows a message of its own.

## [1.0.0] - 2026-09-17

### Security

- A name with a semicolon or a tab could start a formula in a spreadsheet.
- An invented language code on an export caused an error and wasted memory.
- A configuration saved with empty lists broke the plugin until the next restart.

### Changed

- The Albums tab is called Music and counts tracks.
- The table fills the window and keeps its header in place.
- Plays and Plays (all users) show 0 instead of an empty cell.
- Filters on size, runtime and bitrate match the rounded value the table shows.
- Numbers can be typed with a decimal comma.
- Coming back to the page restores the tab, its sort and its page.
- A CSV quotes every text cell that holds a separator.
- An item kept in several versions counts every file and shows no size per hour.

### Fixed

- A filtered table with fewer than five rows vanished in a low window.
- A movie grouped with a version in another library was counted twice on Jellyfin 12.1.
- A movie played in its second version showed no play count and no date.
- Firefox showed rows above the table header after scrolling.
- Opening the page a second time could leave it empty.
- Turning the page right after typing a filter could run past the last page.
- A library that shrank left the table on a page that was gone.
- A saved filter on a column that no longer exists broke the page.
- The page offered more filters than the server accepts.
- Exports in Arabic and Persian wrote a decimal separator no spreadsheet reads.
- A canceled download was logged as a server error.
- A failed request could leave the rows of another tab on screen.
- Expanded rows stayed open after the table changed.
- A first column of numbers lost its indentation.
- Height was shown with digit grouping.
- The API accepted `parentIds` with an invalid id in it.
- The first load of a large table was slow.

### Added

- Filters on any column, up to twenty at once.
- An Inventory entry in the dashboard sidebar.
- The Inventory logo above the table, linking to the project.
- Tracks filed loose beside the albums are listed in the Music tab.
- The plugin shows its logo in the catalog and on the plugins page.
- `Schema` lists the filters each column takes.

## [0.2.0] - 2026-09-10

### Changed

- Played is called Fully played.
- A large export no longer builds up in memory and stops when the browser leaves.
- `Items` and `Export` refuse a sort column they do not know.

### Fixed

- A movie split into several files showed the size of its first file and no runtime.
- Trailers and other extras were listed as items of their own and counted in the totals.
- The frame rate could read 1000 fps.
- An item played to the end showed as played only after the next stop.
- The dropdowns had no arrow, and a disabled button looked clickable.
- A failed first load left the page blank.
- Expanding a level on a large page sent hundreds of requests at once.
- A row with nothing below it lost its alignment and the keyboard focus.
- Long paths were not shortened, and the footer did not wrap in a narrow window.
- Screen readers did not announce a page change or which row a control opens.

### Added

- Rows per page, from 50 to 10000, chosen in the footer and remembered.
- Three columns for playback across all users: Plays, Last played and Fully played by.
- The tab and the export show that they are loading.
- `Schema` reports the language it answered in.

## [0.1.0] - 2026-09-09

### Added

- A table in the dashboard that lists everything in your libraries, down to a single episode.
- 38 columns in the groups General, Video, Audio, Subtitles and Playback.
- Folder rows total size, runtime and item count, and show Mixed where items differ.
- A column selection per level and how far a tab opens, both remembered.
- Search across all levels, sorting on any column and paging.
- Export of the current view as CSV or ODS.
- English, German, Spanish, French and Italian.

[Unreleased]: https://github.com/ivenos/jellyfin_inventory/compare/v1.5.0...HEAD
[1.5.0]: https://github.com/ivenos/jellyfin_inventory/compare/v1.4.0...v1.5.0
[1.4.0]: https://github.com/ivenos/jellyfin_inventory/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/ivenos/jellyfin_inventory/compare/v1.2.0...v1.3.0
[1.2.0]: https://github.com/ivenos/jellyfin_inventory/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/ivenos/jellyfin_inventory/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/ivenos/jellyfin_inventory/compare/v0.2.0...v1.0.0
[0.2.0]: https://github.com/ivenos/jellyfin_inventory/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/ivenos/jellyfin_inventory/releases/tag/v0.1.0
[#19]: https://github.com/ivenos/jellyfin_inventory/issues/19
[#15]: https://github.com/ivenos/jellyfin_inventory/issues/15
[#13]: https://github.com/ivenos/jellyfin_inventory/issues/13
[#12]: https://github.com/ivenos/jellyfin_inventory/issues/12
[#7]: https://github.com/ivenos/jellyfin_inventory/issues/7
[#6]: https://github.com/ivenos/jellyfin_inventory/issues/6
