# Contributing

Everyone here follows the [Code of Conduct](.github/CODE_OF_CONDUCT.md).

## How to contribute

### Issues

- Ask questions with the Question form.
- Report security issues privately, as [SECURITY.md](.github/SECURITY.md) describes.
- Read the [decisions](docs/decisions/README.md) before you propose a change.
- Bigger changes, new features and anything that touches a decision start as an issue. Wait for the maintainer's go-ahead there before you open a pull request.
- A declined request is closed as not planned. It gets a row in the decisions if others would likely propose it again.

### Pull requests

- Small fixes go straight to a pull request.
- One concern per pull request, with tests and a changelog entry for behavior changes.
- At most five open pull requests per person. Drafts don't count.
- Only the author of a pull request and the maintainer commit to it.
- `sh tests/run.sh`, `dotnet format --verify-no-changes` and `ruff format --check` must pass.
- Fill in the pull request template. The test plan names the media types you exercised. Aggregation changes need a series or a season, not only movies.
- Pull requests are squash-merged. The title becomes the commit subject, so it follows [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/).
- Tick the [Contributor License Agreement](.github/CLA.md) box in the pull request description.

### AI tools

- AI tools are fine.
- You understand the problem, what your change does and why it's built that way.
- Read and correct everything a tool wrote before you submit it.
- No autonomous agents. Every issue, pull request and comment is posted by a person, or by a tool that person told to post it.
- Fill in "AI assistance" in the pull request template, with "None" if you used no AI.
- Commits name no co-authors besides the author of the pull request and the maintainer.

## Development

### Build

.NET 10 in the SDK container, targeting Jellyfin 12.0:

```bash
docker run --rm --security-opt label=disable -u "$(id -u):$(id -g)" -e HOME=/tmp \
  -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet build -c Release
```

- The build lands in `Jellyfin.Plugin.Inventory/bin/Release/net10.0/`.
- A server picks it up from a folder of its own under `plugins`, beside a `meta.json` written by `.github/scripts/make-meta.py`, after a restart.

### Tests

`tests/run.sh` builds the plugin, starts a throwaway Jellyfin with it installed and checks the API against fixture videos it generates once:

```bash
sh tests/run.sh
sh tests/run.sh --no-build     # reuse the existing build
sh tests/run.sh --keep         # leave the server up to click through
```

- It needs Docker, python3, curl and the npm registry.
- `PORT` gives a run its own container and working directory. Runs side by side share the build, so all but one take `--no-build`.
- CI runs it once per major and minor Jellyfin release from `targetAbi` in `build.yaml` on, as listed by `tests/versions.py`. The same sweep locally: `for v in $(python3 tests/versions.py); do JELLYFIN_IMAGE=jellyfin/jellyfin:$v sh tests/run.sh; done`
- There are no unit tests on the server side. `tests/page.mjs` renders the page in jsdom against the answers the same run recorded.
- Formatting:

```bash
dotnet format Jellyfin.Plugin.Inventory --verify-no-changes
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
- A comment records only what the code can't show, in one or two lines.
- Scripts that a workflow or the maintainer runs live in `.github/scripts/`.

### Docs

- Write for someone who uses the project. Every sentence helps them install, use or configure it.
- The README covers what the project does, how to install it and how to use it. The full reference, such as every option or the API, lives in `docs/<topic>.md`, and the README links it. A reference that is short and is the usage itself stays in the README.
- The reference describes what each option does, without recommendations or claims like "better". The feature list may name what the project can do.
- Short bullets in plain words, one fact each. No subordinate clauses and no comparisons with other software.
- A rule is stated once, without its reasons.
- A pull request changes only the docs its change makes wrong or incomplete. Rewording and new sections go in pull requests of their own.
- One line per paragraph or list item, no hard wraps.
- Links to files in this repository and image paths are relative.
- Link a project or tool at its first mention on each page.

### Adding a column

- The field on `InventoryRow`, the line that fills it in `InventoryService`, and the entry in `Columns`, made with `Listing` if it lists several values and `MediaTypes` if not every tab can fill it.
- A line in `Fold` if it rolls up to a series, an album or a book, or in `FoldPlayback` or `FoldEveryone` if it is read per user.
- `column.<key>` in every file under `Strings/` and its English name in the README table, in the row of its group, and in `docs/columns.md` if not every tab offers it.
- A column that is not in the README does not exist.
- Keys are fixed once released.

### Translations

- `Strings/en.json` is the source. `tests/check-strings.py` enforces that every other culture carries exactly its keys.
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
- A commit that does more than one thing lists its changes in the body, under the changelog section names as plain words. Changes to CI and tests are listed there too:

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
- Every commit that changes something for users adds its entry under `Unreleased`. CI, tests and refactoring stay out.
- The `Unreleased` heading can name the next version, such as `## [Unreleased] (1.2.0)`. It is higher than the last release. A release then takes only that version.
- An entry is one short sentence in plain words that anyone understands. Details belong in the README.
- What users have to act on after an update starts with `**Breaking:**` and goes under `Changed` or `Removed`.
- An entry that goes back to an issue or a pull request ends with its number: `(#12)`. The release turns the numbers into links.
- No emojis or arrow characters. Versions are joined with `->`.
- `sh .github/scripts/changelog.sh check` checks the format.

### Coding agents

- AGENTS.md is this file. Don't add CLAUDE.md, GEMINI.md or agent skills to the repository.
- Read the [decisions](docs/decisions/README.md) first, and the linked file of each decision your change touches.
- If your task goes against a decision, tell the user which one and check whether you bring a case or finding it doesn't cover. Name that case in the pull request.
- Run the commands under Tests. Report what failed or didn't run.
- Fill in "AI assistance" with the tool, the model and what you wrote. The user checks it before submitting.
- Leave the boxes under Checklist and Contributor License Agreement to the user.
- Open a pull request only when the user asks, and as a draft.

## Maintenance

### Decisions

- Every decision is a row in [docs/decisions/README.md](docs/decisions/README.md). IDs count up from ADR-0001.
- A row records a decision that rules out a change someone would likely propose. What the code, the README or the docs already show gets no row.
- A decision with weighed options or consequences for the design also gets a file `NNNN-title-with-dashes.md` in the [MADR 4.0.0 minimal format](https://github.com/adr/madr/blob/4.0.0/template/adr-template-minimal.md). Its row links the file, with the file's title as link text.
- A row that gets a file keeps its ID.
- Decisions aren't rewritten. A change of course gets a new ID, and the old row reads `Replaced by ADR-NNNN. ~~old decision~~`.
- A decision is discussed in its issue and lands with the pull request that implements it.
- A decision that goes back to an issue or a pull request ends with its number, linked with the full URL: `([#12](https://github.com/ivenos/jellyfin_inventory/issues/12))`.
- `sh .github/scripts/decisions.sh` checks the table against the files.

### Releases

- Run the Release workflow with the new version, such as `1.5.0`, or leave it empty to take the version that the `Unreleased` heading names. It runs the tests, turns `Unreleased` into that version, tags the commit and builds a draft release with the plugin archive and the notes from `CHANGELOG.md`.
- A tag pushed by hand builds the draft too, from the section of its version.
- A version that is not three numbers is refused.
- GitHub keeps a signed build provenance of the plugin archive.
- Publishing the draft adds the version to `manifest.json`, with the release notes as its changelog. Publishing it as a pre-release does not.
- Notes edited after publishing, and a release that is deleted, reach `manifest.json` by hand.
- Rebuild the README animation before every release.
- A published release is final. Its tag and files can't change.

### Dependencies

- [Renovate](https://docs.renovatebot.com/) opens the bumps and the fixes for known vulnerabilities. [Dependabot](https://docs.github.com/en/code-security/dependabot) stays off.
- Renovate merges every update on its own once CI passes, except for these, which the maintainer merges:
  - major updates, other than those of [GitHub Actions](https://docs.github.com/en/actions) and of tools that only build or test
  - minor updates of the base image, other than those of `alpine`
  - updates of `actions/attest`, `actions/upload-artifact` and `softprops/action-gh-release`
  - a package that replaces another
- Renovate opens lock file maintenance and updates of test tools only on Saturdays and Sundays.
- From the first release on, Renovate adds the bumps that reach users to the changelog under `Changed`, not GitHub Actions, test tools or lock file refreshes. The release adds the numbers of their pull requests. Other pull requests don't bump dependencies.
- GitHub Actions and base images stay on version tags, not commit SHAs or digests.
- A dependency that Renovate doesn't track goes into the changelog with `sh .github/scripts/changelog.sh dependency NAME FROM TO`.
- `Jellyfin.Controller`, `Jellyfin.Model`, and the Jellyfin and SDK images in `tests/run.sh` move by hand, with the Jellyfin version.

### Jellyfin versions

- A new Jellyfin release moves these together: the `Jellyfin.Controller` and `Jellyfin.Model` versions, `targetAbi` in `build.yaml`, `IMAGE` in `tests/run.sh`, and the version named in the README and under Build. `tests/run.sh` checks that they agree.
- `targetAbi` is the floor of the test matrix.
- `node .github/scripts/language-names.mjs` rewrites `Jellyfin.Plugin.Inventory/LanguageNames.json` from Jellyfin's language list for the `Jellyfin.Controller` version. Run it after a move. The names come from the CLDR data of your Node version.
- The dashboard around the demo is drawn after Jellyfin's own in `demo/web/shell.js` and `demo.css`, in Jellyfin's words from `demo/web/strings.js`. It follows a redesign by hand, and `.github/scripts/screenshots.sh` warns when the two differ.
- A new .NET release also moves `TargetFramework` in the csproj, `framework` in `build.yaml`, `SDK_IMAGE` in `tests/run.sh`, the SDK image in the release workflow and under Build, and `net10.0` in the output path in `tests/run.sh`, `demo/serve.sh`, the release workflow and under Build, and the version named under Build and Code style.
