# Architecture

The plugin adds a page to the dashboard and an [API](../api.md) that the page uses. The server builds the rows from what Jellyfin has stored about each item, keeps them in memory and searches, filters, sorts and pages them itself. When a library or its playback data changes, it builds the affected rows again on the next request.

## Goals

- Inventory shows administrators what their libraries hold, from a whole series down to a single episode, with the technical details of each file.
- It helps find what to clean up or replace, such as duplicates, large files or low resolutions.

## Non-goals

- Changing media: no deleting, renaming, converting or editing of metadata. Only collections and playlists can be changed.
- Reading the files itself. Inventory shows what Jellyfin's scan recorded.
- A page for users who aren't administrators.

## Decisions

To reopen a decision, describe a concrete case where it causes a problem. Preferring another solution isn't enough.

- Where the files under a row differ, the row sums them up, such as Mixed, instead of showing each value.
- The page address carries the filters. They aren't stored on the server ([#15](https://github.com/ivenos/jellyfin_inventory/issues/15)).
- The page number stays out of the page address.
- Resolution classes use width and height together, so 2560x1080 counts as 1440p and a cropped picture keeps the class of its width ([#7](https://github.com/ivenos/jellyfin_inventory/issues/7)).
- A new collection with the name of an existing one goes into it. Playlists with the same name stay separate.
- Checkboxes show only in selection mode.
- No per-tab column choice for the `Version` level, which only the API lists.
- An export doesn't put the show, album or book in front of a name. A search shows it only when the name doesn't already start with it.
