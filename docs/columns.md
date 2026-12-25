# Columns

## Columns per tab

- Series, Season and Episode: Series only.
- Artists: Music and Music videos only.
- Authors and Narrators: Books and Audiobooks only.
- Books and Photos: no Playlists, Items, Duration, Size/hour, Bitrate, audio, video or subtitle columns.
- Photos keep Resolution and Height.
- Music and Audiobooks: no video or subtitle columns.
- Books, Audiobooks and Photos: no Duplicates.

Columns chosen earlier stay available even if the tab can't fill them.

## Values

- Where the versions or items under a row differ, it shows Mixed.
- Where their quality differs, it shows the lowest with a plus, such as 720p+.
- HDR shows SDR, HDR10, HDR10+, HLG or Dolby Vision, with the format Dolby Vision falls back to in brackets.
- Audio and subtitle languages show the code Jellyfin uses. Different spellings such as ger, de and German count as one language. Regional variants that Jellyfin keeps apart, such as pt-br, stay separate.

## Sorting, search and filters

- Name sorts by the sort title. Without one, a leading The, A or An is ignored. `SortRemoveWords` in the server's `system.xml` changes these words.
- A search shows the show, album or book in front of what it finds below them.
- A filter on a column the tab can't fill is dimmed and doesn't apply.

## Duplicates

The column counts other items of the tab with the same title.

- Films, series, music videos and videos match by TMDb, IMDb or TheTVDB id.
- Albums and tracks match by MusicBrainz id.
- Seasons and episodes match by their number in the same show.
- A show that Jellyfin merges from several folders of a library is one row, so only its episodes kept twice count.
- Versions of one item don't count. Items without an id stay empty.
