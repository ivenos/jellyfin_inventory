# Contributing

Everyone here follows the [Code of Conduct](.github/CODE_OF_CONDUCT.md).

## How to contribute

### Issues

- Report security issues privately, as [SECURITY.md](.github/SECURITY.md) describes.
- Read the [goals, non-goals and decisions](docs/architecture/README.md) before you propose a change.
- Open an issue first for new features, bigger changes and changes to a decision. Open the pull request once the maintainer agrees.

### Pull requests

- Small fixes don't need an issue.
- A pull request changes one thing. If it changes behavior, it includes tests and a changelog entry.
- At most five open pull requests per person. Drafts don't count.
- Only you and the maintainer add commits to your pull request.
- `dotnet test`, `dotnet format --verify-no-changes` and `ruff format --check` must pass.
- Fill in the pull request template.
- Pull requests are squash-merged. The title becomes the commit subject, so it follows [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/).
- Tick the [Contributor License Agreement](.github/CLA.md) box in the pull request description.

### AI tools

- You can use AI tools.
- Submit only changes you understand: the problem, what the change does and why it's built that way.
- Read and correct everything a tool wrote before you submit it.
- No autonomous agents. A person posts every issue, pull request and comment, or tells a tool to post it.
- Fill in "AI assistance" in the pull request template. If you didn't use AI, write "None".
- Only you and the maintainer can be co-authors of a commit.

## Development

### Build

.NET 10 in the SDK container, targeting Jellyfin 12.0:

```bash
docker run --rm --security-opt label=disable -u "$(id -u):$(id -g)" -e HOME=/tmp \
  -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet build Jellyfin.Plugin.Inventory -c Release
```

- The build lands in `Jellyfin.Plugin.Inventory/bin/Release/net10.0/`.
- A server picks it up from a folder of its own under `plugins`, beside a `meta.json` written by `.github/scripts/make-meta.py`, after a restart.

### Tests

`dotnet test` builds the plugin, starts throwaway Jellyfin servers with it installed and checks the API and the page against sample media:

```bash
dotnet test -c Release
dotnet test -c Release -- --filter-class '*.ExportTests'     # one class
```

- It needs the .NET 10 SDK, Docker, python3 and the npm registry.
- The first run makes the media and a scanned library and keeps both in `~/.cache/jellyfin-inventory-tests`. Every server starts from a copy.
- Tests that change nothing share one server through `[Collection<Reading>]`. The others get a server for their class through `IClassFixture<Fresh>`. Every test passes alone and in any order.
- `tests/page.mjs` renders the page in jsdom against answers of the server and holds what it has to show.
- `sh demo/serve.sh` starts a Jellyfin with the plugin and a sample library to click through.
- CI runs the tests once per major and minor Jellyfin release from `targetAbi` in `build.yaml` on, as listed by `tests/versions.py`. The same sweep locally: `for v in $(python3 tests/versions.py); do JELLYFIN_IMAGE=jellyfin/jellyfin:$v dotnet test -c Release; done`
- The compatibility tests always include the newest version of Jellyfin, without a waiting period.
- Formatting:

```bash
dotnet format --verify-no-changes
ruff format --check
```

### Code style

- C# on .NET 10, formatted with `dotnet format` and the rules in `.editorconfig`, no line length limit. Python scripts are formatted with ruff.
- Formatters run with their defaults and `.editorconfig`, and CI checks the formatting.
- Shell scripts pass [ShellCheck](https://www.shellcheck.net/) and [shfmt](https://github.com/mvdan/sh): `bash .github/scripts/shell-scripts.sh | xargs -0 shellcheck -S warning` and `bash .github/scripts/shell-scripts.sh | xargs -0 shfmt -d`.
- Analyzers run with `AnalysisMode=AllEnabledByDefault` and warnings are errors.
- XML documentation on public types and members, one type per file, named after it.
- An attribute the scan did not record is null, not zero.
- American English in code, comments, tests and docs.
- Comment only what the code can't show, in one or two lines.
- Scripts that a workflow or the maintainer runs live in `.github/scripts/`.

### Docs

- Write for someone who uses the project. Every sentence helps them install, use or configure it.
- The README takes a new user from the installation to normal use. No step needs something that only a later section explains.
- Its sections come in this order: Features, Installation, Usage, Configuration or Environment variables, sections only this project has, Documentation, License. Leave out the ones the project doesn't need, except the last two.
- Settings go in the README if one table covers them. Otherwise the README links the page that describes them.
- Special cases and long references go in `docs/<topic>.md`. Documentation in the README links these pages, first what most users need, then special cases, then Architecture and Contributing.
- Short bullets in plain words, one fact each, stated once. No reasons, no recommendations and no comparisons with other software.
- Change only the docs that your change makes wrong or incomplete. Open a separate pull request to reword something or add other sections.
- One line per paragraph or list item, no hard wraps.
- Links to files in this repository and image paths are relative. Link a project or tool at its first mention on each page.

### Adding a column

- The field on `InventoryRow`, the line that fills it in `InventoryService`, and the entry in `Columns`, made with `Listing` if it lists several values and `MediaTypes` if not every tab can fill it.
- A line in `Fold` if it rolls up to a series, an album or a book, or in `FoldPlayback` or `FoldEveryone` if it is read per user.
- `column.<key>` in every file under `Strings/` and its English name in the README table, in the row of its group, and in `docs/columns.md` if not every tab offers it.
- Document every column in the README.
- Keys are fixed once released.

### Translations

- `Strings/en.json` is the source. The tests check that every other culture carries exactly its keys.
- A new language also needs its words in `demo/web/strings.js`, taken from jellyfin-web's `src/strings`.
- A language is one file named after the culture: `pt-BR.json` for a regional variant, `pt.json` for the language.
- Take the wording from Jellyfin's own `strings/` where the term there fits.
- Counts are two-form, `ItemsOne` and `ItemsMany`. A language that needs a separate few or many form needs new keys and a change to the page.

### The configuration page

- Take colors from the theme variables (`--jf-palette-*`), never from a literal outside a `var()` fallback.
- Controls are `emby-input`, `emby-button` and `emby-select`, each with the class the web client would add to it.
- An input carries the class without `is="emby-input"`.
- The page is a flex column in the height the web client gives it, and the table takes what is left. Nothing is sized in `vh`.
- The table header sticks as a `thead`, not cell by cell.
- Nothing waits for the web client's upgrade module. Anything it would insert, such as the arrow on a select, the page draws itself.

### Demo

Everything under `demo/` belongs to one sample library, which the README animation and the web demo are both taken from.

- `demo/serve.sh` starts a Jellyfin with the plugin and that library, on the newest release the test matrix covers. The media files are empty: `library.py` writes what ffprobe would say about each, and `probe.sh` answers with it. What Jellyfin reads only from the files themselves, such as genres and people, `setup.py` sets through the API, along with a few collections and playlists.
- `.github/scripts/screenshots.sh` rebuilds the README animation from it, without the films kept in several versions. Run it when a change alters what the page looks like.
- `demo/record.sh` records it into `demo/web/data.json` and checks the web demo against the server. `python3 -m http.server` in the repository then shows the demo under `/demo/web/`.
- The web demo answers the page from that recording. A change to how the API filters, sorts or exports goes into `backend.js` or `export.js` there too, or the check fails.
- The Demo workflow runs that check on every push to main and every pull request. On a release, once a month and when started by hand it runs it on the latest release and keeps that `demo/web/` as the artifact `demo`, which is what a site showing the demo fetches.

### Commits

- Conventional Commits with a short imperative subject.
- If a commit changes several things, list them in the body under the names of the changelog sections, without Markdown headings. Include changes to CI and tests:

```
Added
- A Quality column that sorts and filters by class

Changed
- CI tests every Jellyfin release from 12.0 on

Fixed
- A DVD folder counted only its first file
```

### Changelog

- `CHANGELOG.md` follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), with the sections in the order Security, Removed, Changed, Deprecated, Fixed, Added.
- Every commit that changes something for users adds an entry under `Unreleased`. Changes to CI, tests and internal code get none.
- An entry is one short sentence in plain words that anyone understands. Details belong in the README.
- If users have to do something after an update or can no longer do something that worked before, the entry starts with `**Breaking:**` and goes under `Changed` or `Removed`.
- If an entry comes from an issue or a pull request, it ends with the number: `(#12)`. The release turns the numbers into links.
- `sh .github/scripts/changelog.sh check` checks the format.

### Coding agents

- AGENTS.md is this file. Don't add CLAUDE.md, GEMINI.md or agent skills to the repository.
- Read the [goals, non-goals and decisions](docs/architecture/README.md) first. If a goal or decision that affects your change links a file, read that file too.
- If your task goes against a non-goal or a decision, tell the user which one. Look for a concrete case where it causes a problem, and describe that case in the pull request.
- Run the commands under Tests. Report what failed or didn't run.
- Fill in "AI assistance" with the tool, the model and what you wrote. The user checks it before submitting.
- Leave the boxes under Checklist and Contributor License Agreement to the user.
- Open a pull request only when the user asks, and as a draft.

## Maintenance

### Architecture

- [docs/architecture/README.md](docs/architecture/README.md) describes how the project works, its goals, its non-goals and its decisions. It always shows the current state: a pull request that changes a decision also updates its text, and decisions that no longer apply are removed.
- A non-goal is a whole area the project leaves out. A decision is a single change the project won't make, although someone is likely to propose it. Don't list what the code, the README or the docs already show.
- If a goal or decision needs a longer explanation, it also gets its own file, `docs/architecture/<topic>.md`. The README there sums it up and links the file. The file starts with what applies. `## Rationale and alternatives` gives the reasons and compares the other options, and `## Drawbacks` lists the disadvantages.
- If a decision comes from an issue or a pull request, it ends with the number, linked with the full URL: `([#12](https://github.com/ivenos/jellyfin_inventory/issues/12))`.
- To refer to a line of `docs/architecture/README.md` in an issue, pull request or review, use a permalink. `gh browse docs/architecture/README.md:12 --commit -n` prints one.

### Releases

- To make a release, run the Release workflow and enter the new version. It has to be higher than the last release.
- If you enter no version, the workflow takes it from the `Unreleased` heading, written as `## [Unreleased] (1.2.0)`. If the heading names a version, only that version can be released.
- The workflow runs the tests, turns `Unreleased` into the new version, tags the commit and creates a draft release with the plugin archive and the notes from `CHANGELOG.md`.
- If a run failed or you pushed a tag by hand, the tag has no release yet. Re-run the failed jobs, or run the Release workflow with the version of the tag.
- The workflow refuses a tag that is older than the newest release.
- A version that is not three numbers is refused.
- The plugin archive has a signed record of the commit and workflow that built it.
- Publishing the draft adds the version to `manifest.json`, with the release notes as its changelog. Publishing it as a pre-release does not.
- Notes edited after publishing, and a release that is deleted, reach `manifest.json` by hand.
- Rebuild the README animation before a release if the page looks different than in the last one.
- A published release is final. Its tag and files can't change.

### Dependencies

- [Renovate](https://docs.renovatebot.com/) opens pull requests for updates and for known vulnerabilities. [Dependabot](https://docs.github.com/en/code-security/dependabot) stays off.
- Renovate merges most updates on its own once CI passes. `.github/renovate.json` lists the ones the maintainer merges.
- After the first release, Renovate adds updates that affect users to the changelog under `Changed`. Don't update dependencies in other pull requests.
- [GitHub Actions](https://docs.github.com/en/actions) and base images use version tags, not commit SHAs or digests.
- If Renovate doesn't track a dependency, add its update to the changelog with `sh .github/scripts/changelog.sh dependency NAME FROM TO`.
- `Jellyfin.Controller`, `Jellyfin.Model`, the Jellyfin image in `tests/Tool.cs` and the SDK image move by hand, with the Jellyfin version.
- The release and test workflows use the same `dotnet-version`, and Renovate moves it. It can be newer than `TargetFramework`.

### Jellyfin versions

- A new Jellyfin release moves these together: the `Jellyfin.Controller` and `Jellyfin.Model` versions, `targetAbi` in `build.yaml`, `Image` in `tests/Tool.cs`, and the version named in the README and under Build. The tests check that they agree.
- `targetAbi` is the floor of the test matrix.
- `node .github/scripts/language-names.mjs` rewrites `Jellyfin.Plugin.Inventory/LanguageNames.json` from Jellyfin's language list for the `Jellyfin.Controller` version. Run it after a move. The names come from the CLDR data of your Node version.
- The dashboard around the demo is drawn after Jellyfin's own in `demo/web/shell.js` and `demo.css`, in Jellyfin's words from `demo/web/strings.js`. It follows a redesign by hand, and `.github/scripts/screenshots.sh` warns when the two differ.
- A new .NET release also moves `TargetFramework` in both csproj files, `framework` in `build.yaml`, the SDK image in `demo/serve.sh` and under Build, and `net10.0` in the output path in the csproj of the tests, `demo/serve.sh`, the release workflow and under Build, and the version named under Build, Tests and Code style.
