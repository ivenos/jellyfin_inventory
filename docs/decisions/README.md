# Decisions

Reopen one of these with a case it gets wrong, not with a preference.

| ID | Decision |
|---|---|
| ADR-0001 | Where the files under a row differ, the row sums them up, such as Mixed, instead of showing each value. |
| ADR-0002 | The page address carries the filters. They aren't stored on the server ([#15](https://github.com/ivenos/jellyfin_inventory/issues/15)). |
| ADR-0003 | The page number stays out of the page address. |
| ADR-0004 | Resolution classes use width and height together, so 2560x1080 counts as 1440p and a cropped picture keeps the class of its width ([#7](https://github.com/ivenos/jellyfin_inventory/issues/7)). |
| ADR-0005 | A new collection with the name of an existing one goes into it. Playlists with the same name stay separate. |
| ADR-0006 | Checkboxes show only in selection mode. |
| ADR-0007 | No per-tab column choice for the `Version` level, which only the API lists. |
| ADR-0008 | An export doesn't put the show, album or book in front of a name. A search shows it only when the name doesn't already start with it. |
