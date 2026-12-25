# Architecture

The plugin adds a page to the dashboard and an [API](../api.md) that the page uses. The server builds the rows from what Jellyfin has stored about each item, keeps them in memory and searches, filters, sorts and pages them itself. When a library or its playback data changes, it builds the affected rows again on the next request.

## Goals

- Inventory shows administrators what their libraries hold, from a whole series down to a single episode, with the technical details of each file.
- It helps find what to clean up or replace, such as duplicates, large files or low resolutions.

## Non-goals

- Changing media: no deleting, renaming, converting or editing of metadata. Only collections and playlists can be changed.
- Reading the files itself. Inventory shows what Jellyfin's scan recorded.
- A page for users who aren't administrators.
- Correcting files that don't follow Jellyfin's folder and naming rules for [movies](https://jellyfin.org/docs/general/server/media/movies/), [shows](https://jellyfin.org/docs/general/server/media/shows/), [music](https://jellyfin.org/docs/general/server/media/music/) and [books](https://jellyfin.org/docs/general/server/media/books/). Inventory shows them the way Jellyfin reads them. It's a bug only if data is lost or the whole page fails.

## Decisions

To reopen a decision, describe a concrete case where it causes a problem. Preferring another solution isn't enough.

- Where the files under a row differ, the row sums them up, such as Mixed, instead of showing each value.
- A show kept in several folders of a library is one row when Jellyfin merges it, like on Jellyfin's own pages. The files of an episode kept twice stay separate rows, so the copies are easy to find.
- The page address carries the filters. They aren't stored on the server ([#15](https://github.com/ivenos/jellyfin_inventory/issues/15)).
- The page number stays out of the page address, so coming back from a title starts at page 1.
- Resolution classes use width and height together, so 2560x1080 counts as 1440p and a cropped picture keeps the class of its width ([#7](https://github.com/ivenos/jellyfin_inventory/issues/7)).
- Audiobooks follow the [folder structure Jellyfin recommends](https://jellyfin.org/docs/general/server/media/books/), one folder per book. Only plain disc folders such as CD1 or Disc 2 count toward the book above them, `Part 1` is a book of its own.
- A new collection with the name of an existing one goes into it, unless that is a folder in a library. Playlists with the same name stay separate.
- Checkboxes show only in selection mode.
- The icon buttons in the selection bar have the same muted color as the other icon buttons.
- Rows with the same value in the sorted column aren't sorted any further, such as search results of the same name by album or series.
- No per-tab column choice for the `Version` level, which only the API lists.
- An export doesn't put the show, album or book in front of a name. A search shows it only when the name doesn't already start with it.
