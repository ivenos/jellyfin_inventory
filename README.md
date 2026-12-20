<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset=".github/assets/jellyfin_inventory-logo-on-dark.svg">
  <source media="(prefers-color-scheme: light)" srcset=".github/assets/jellyfin_inventory-logo-on-light.svg">
  <img alt="Inventory" src=".github/assets/jellyfin_inventory-logo-auto.svg" width="50%">
</picture>

<a href="https://inventory.ivenos.de"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/Try_the_demo.svg?variant=outline&amp;mode=dark&amp;logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCI%2BPHBhdGggZD0iTTUgNWEyIDIgMCAwIDEgMy4wMDgtMS43MjhsMTEuOTk3IDYuOTk4YTIgMiAwIDAgMSAuMDAzIDMuNDU4bC0xMiA3QTIgMiAwIDAgMSA1IDE5eiIvPjwvc3ZnPg%3D%3D&amp;logoColor=00A4DC"><img alt="Demo" src="https://shieldcn.dev/badge/Try_the_demo.svg?variant=outline&amp;mode=light&amp;logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCI%2BPHBhdGggZD0iTTUgNWEyIDIgMCAwIDEgMy4wMDgtMS43MjhsMTEuOTk3IDYuOTk4YTIgMiAwIDAgMSAuMDAzIDMuNDU4bC0xMiA3QTIgMiAwIDAgMSA1IDE5eiIvPjwvc3ZnPg%3D%3D&amp;logoColor=00A4DC"></picture></a>
<a href="#installation"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/Jellyfin-12.0%2B.svg?variant=outline&amp;mode=dark&amp;logo=jellyfin&amp;logoColor=00A4DC"><img alt="Jellyfin compatibility" src="https://shieldcn.dev/badge/Jellyfin-12.0%2B.svg?variant=outline&amp;mode=light&amp;logo=jellyfin&amp;logoColor=00A4DC"></picture></a>
<a href="https://github.com/ivenos/jellyfin_inventory/releases"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/github/downloads/ivenos/jellyfin_inventory.svg?variant=outline&amp;mode=dark&amp;logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCIgZmlsbD0ibm9uZSIgc3Ryb2tlPSJjdXJyZW50Q29sb3IiIHN0cm9rZS13aWR0aD0iMiIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIj48cGF0aCBkPSJNMjEgMTV2NGEyIDIgMCAwIDEtMiAySDVhMiAyIDAgMCAxLTItMnYtNCIvPjxwYXRoIGQ9Im03IDEwIDUgNSA1LTUiLz48cGF0aCBkPSJNMTIgMTVWMyIvPjwvc3ZnPg%3D%3D&amp;logoColor=3FB950"><img alt="Downloads" src="https://shieldcn.dev/github/downloads/ivenos/jellyfin_inventory.svg?variant=outline&amp;mode=light&amp;logo=data%3Aimage%2Fsvg%2Bxml%3Bbase64%2CPHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciIHZpZXdCb3g9IjAgMCAyNCAyNCIgZmlsbD0ibm9uZSIgc3Ryb2tlPSJjdXJyZW50Q29sb3IiIHN0cm9rZS13aWR0aD0iMiIgc3Ryb2tlLWxpbmVjYXA9InJvdW5kIiBzdHJva2UtbGluZWpvaW49InJvdW5kIj48cGF0aCBkPSJNMjEgMTV2NGEyIDIgMCAwIDEtMiAySDVhMiAyIDAgMCAxLTItMnYtNCIvPjxwYXRoIGQ9Im03IDEwIDUgNSA1LTUiLz48cGF0aCBkPSJNMTIgMTVWMyIvPjwvc3ZnPg%3D%3D&amp;logoColor=1A7F37"></picture></a>
<a href="https://github.com/sponsors/ivenos"><picture><source media="(prefers-color-scheme: dark)" srcset="https://shieldcn.dev/badge/Sponsor.svg?variant=outline&amp;mode=dark&amp;logo=githubsponsors&amp;logoColor=DB61A2"><img alt="Sponsor" src="https://shieldcn.dev/badge/Sponsor.svg?variant=outline&amp;mode=light&amp;logo=githubsponsors&amp;logoColor=BF3989"></picture></a>


Inventory is a Jellyfin plugin that puts everything in your libraries into one sortable, searchable and filterable table in the dashboard, from a whole series down to a single episode.

<img alt="The movies sorted by size and filtered to AV1, the series expanded to episodes, three episodes picked for a collection and the export menu" src=".github/assets/inventory.avif">

</div>

---

## Installation

Requires Jellyfin 12.0 or newer. Older servers do not list this plugin.

1. Add this repository under Dashboard → Plugins → Manage Repositories → New Repository, with any name:
   ```
   https://raw.githubusercontent.com/ivenos/jellyfin_inventory/main/manifest.json
   ```
2. Install the Inventory plugin from the catalog, under General, and restart Jellyfin.
3. Open the Inventory page under Plugins in the dashboard sidebar.

Manual install: unpack the [latest release](https://github.com/ivenos/jellyfin_inventory/releases/latest) into `plugins/Inventory` in Jellyfin's data directory (`/config/plugins` in Docker).

## Columns

| Group | Columns |
| --- | --- |
| General | Name, Series, Season, Episode, Year, Genres, Collections, Playlists, Artists, Authors, Narrators, Library, Items, Duplicates, Container, Size, Duration, Size/hour, Bitrate, Date added, Path |
| Video | Video codec, Profile, Resolution, Quality, Height, Video bitrate, Framerate, Bit depth, HDR, Dolby Vision, Pixel format, Interlaced |
| Audio | Audio codec, Layout, Channels, Audio bitrate, Sample rate, Spatial, Audio tracks, Audio languages |
| Subtitles | Subtitle tracks, Subtitle languages |
| Playback | Last played, Last played (all users), Plays, Plays (all users), Fully played, Fully played by |

- Name sorts by the sort title, else without a leading The, A or An.
- `SortRemoveWords` in the server's `system.xml` changes these words.
- Each tab offers the columns it can fill, plus any chosen before.
- A filter on a column the tab cannot fill is dimmed there and does not apply.
- A search shows the show, album or book in front of what it finds below them.
- Films, episodes, music videos and videos in several versions open to them.
- Where versions differ, a row shows Mixed.
- Where quality differs, a row shows the lowest with a plus, such as 720p+.
- HDR shows SDR, HDR10, HDR10+, HLG or Dolby Vision, with the layer Dolby Vision falls back on in brackets.
- Audio and subtitle languages show the code Jellyfin keeps for them, such as deu for ger, de, de-DE, German and Deutsch. Variants Jellyfin keeps apart, such as pt-br, stay apart.
- Duplicates counts other items of the tab with the same title.
- Which tab offers which column, and how Duplicates matches, is in the [column reference](docs/columns.md).

## API

Endpoints, parameters and filters are in the [API reference](docs/api.md).

## Contributing

[CONTRIBUTING.md](CONTRIBUTING.md) explains how to contribute and how the project is maintained.

## License

Copyright © Iven Schlösser. The Inventory plugin is free software, licensed under the [GNU General Public License v3.0 only](LICENSE). You may use, modify and redistribute it. Anyone distributing a modified version must release it under the same license and make its source code available.

It builds on the Jellyfin.Controller and Jellyfin.Model packages, licensed under the GNU General Public License v3.0 only. The title of its dashboard page is set in Plus Jakarta Sans, whose Latin letters it embeds under the SIL Open Font License 1.1.

The Inventory plugin is not affiliated with or endorsed by the Jellyfin project.
