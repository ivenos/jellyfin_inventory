#!/bin/sh
# Builds the plugin, runs it in a throwaway Jellyfin, and checks the API against known fixtures.
set -eu

IMAGE="${JELLYFIN_IMAGE:-jellyfin/jellyfin:12.0}"
SDK_IMAGE="${SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}"
NODE_IMAGE="${NODE_IMAGE:-node:26-alpine}"
JSDOM_VERSION="${JSDOM_VERSION:-31.0.1}"
PORT="${PORT:-8097}"
CONTAINER="${CONTAINER:-jellyfin-inventory-test-$PORT}"
WORK="${INVENTORY_TEST_DIR:-$HOME/.cache/jellyfin-inventory-test-$PORT}"
ROOT=$(CDPATH='' cd -- "$(dirname -- "$0")/.." && pwd)
export ROOT WORK
BUILD=1
KEEP=0
REACHED_END=0
PASS=0
FAIL=0

for arg in "$@"; do
    case "$arg" in
    --no-build) BUILD=0 ;;
    --keep) KEEP=1 ;;
    *)
        echo "usage: $0 [--no-build] [--keep]" >&2
        exit 2
        ;;
    esac
done

cleanup() {
    status=$?
    if [ "$status" != 0 ] && [ "$REACHED_END" != 1 ]; then
        echo "the run stopped before its summary (exit $status)" >&2
        docker logs "$CONTAINER" 2>&1 | tail -20 >&2
    fi
    [ "$KEEP" = 1 ] && {
        echo "Instance left at http://localhost:$PORT (admin / inventorytest)"
        return
    }
    docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
}

refused() {
    echo "the server refused ${2:-POST} $1" >&2
    docker logs "$CONTAINER" 2>&1 | tail -20 >&2
    exit 1
}
trap cleanup EXIT
trap 'exit 130' INT TERM

curl() { command curl --max-time 120 "$@"; }

# printf, because the echo of dash, which is sh on the CI runner, reads backslashes in a value.
check() {
    if [ -z "$2" ] || [ "$2" = "<unparseable>" ] || [ "$3" = "<unparseable>" ]; then
        FAIL=$((FAIL + 1))
        printf "FAIL %s: a value could not be read ('%s' vs '%s')\n" "$1" "$2" "$3"
    elif [ "$2" = "$3" ]; then
        PASS=$((PASS + 1))
    else
        FAIL=$((FAIL + 1))
        printf "FAIL %s: expected '%s', got '%s'\n" "$1" "$3" "$2"
    fi
}

api() {
    curl -sf --max-time 120 "http://localhost:$PORT/$1" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" && return
    echo "the api answered $1 with $(curl -s --max-time 120 -o /dev/null -w '%{http_code}' \
        "http://localhost:$PORT/$1" -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" >&2
    return 1
}

field() {
    python3 -c "import sys,json;print($1)" 2>/dev/null || echo "<unparseable>"
}

echo "== $IMAGE =="
echo "== strings =="
python3 "$ROOT/tests/check-strings.py" "$ROOT/Jellyfin.Plugin.Inventory/Strings"

mkdir -p "$WORK"
python3 -c "
import pathlib, re, sys
html = pathlib.Path(sys.argv[1]).read_text(encoding='utf-8')
scripts = re.findall(r'<script[^>]*>(.*?)</script>', html, re.S)
if not scripts:
    raise SystemExit('configPage.html carries no script block')
pathlib.Path(sys.argv[2]).write_text('\n'.join(scripts), encoding='utf-8')
" "$ROOT/Jellyfin.Plugin.Inventory/Configuration/configPage.html" "$WORK/page.js"
check "the page script parses" \
    "$(docker run --rm --security-opt label=disable -v "$WORK:/w:ro" "$NODE_IMAGE" \
        node --check /w/page.js >/dev/null 2>&1 && echo ok || echo broken)" "ok"

# Only the tabs that hold something reach the schema, so an empty level would go unnamed.
check "every tab and every level a tab can hold is named in the strings" \
    "$(python3 -c "
import json, pathlib, re, os
tabs = re.findall(r'^\s*\[(BaseItemKind\.[^\]]+)\]', pathlib.Path(os.environ['ROOT'] + '/Jellyfin.Plugin.Inventory/Hierarchy.cs').read_text(encoding='utf-8'), re.M)
tabs = [re.findall(r'BaseItemKind\.(\w+)', tab) for tab in tabs]
strings = json.loads(pathlib.Path(os.environ['ROOT'] + '/Jellyfin.Plugin.Inventory/Strings/en.json').read_text(encoding='utf-8'))
wanted = {'level.' + k for tab in tabs for k in tab} | {'mediaType.' + (tab[-1] if tab[0] == 'Folder' else tab[0]) for tab in tabs} | {'level.Version'}
missing = sorted(wanted - set(strings))
print('ok' if tabs and not missing else missing)")" "ok"
check "the readme lists exactly the columns there are" \
    "$(python3 -c "
import json, pathlib, re, os
root = pathlib.Path(os.environ['ROOT'])
groups = {}
for key, group in re.findall(r'(?:new|Listing)\(\"([^\"]+)\",\s*([A-Za-z]+|\"[A-Za-z]+\")',
                             (root / 'Jellyfin.Plugin.Inventory/Columns.cs').read_text(encoding='utf-8')):
    strings = json.loads((root / 'Jellyfin.Plugin.Inventory/Strings/en.json').read_text(encoding='utf-8'))
    groups.setdefault(strings['group.' + group.strip('\"')], []).append(strings['column.' + key])
listed = {}
for line in re.search(r'## Columns\n\n(.*?)\n\n', (root / 'README.md').read_text(encoding='utf-8'), re.S).group(1).splitlines()[2:]:
    cells = [c.strip() for c in line.strip('|').split('|')]
    listed[cells[0]] = [c.strip() for c in cells[1].split(',')]
print('ok' if listed == groups else [listed, groups])")" "ok"

check "every file names the same jellyfin version" \
    "$(python3 -c "
import pathlib, re, os
root = pathlib.Path(os.environ['ROOT'])
seen = {
    'build.yaml': (r'^targetAbi: \"(\d+\.\d+)', 'build.yaml'),
    'csproj': (r'\"Jellyfin\.\w+\" Version=\"(\d+\.\d+)', 'Jellyfin.Plugin.Inventory/Jellyfin.Plugin.Inventory.csproj'),
    'run.sh': (r'jellyfin/jellyfin:(\d+\.\d+)', 'tests/run.sh'),
    'README.md': (r'Jellyfin[ -](\d+\.\d+)', 'README.md'),
    'CONTRIBUTING.md': (r'Jellyfin (\d+\.\d+)', 'CONTRIBUTING.md'),
}
found = {name: sorted(set(re.findall(p, (root / f).read_text(encoding='utf-8'), re.M)))
         for name, (p, f) in seen.items()}
print('ok' if all(v == list(found['build.yaml']) for v in found.values()) and found['build.yaml'] else found)")" "ok"

check "the plugin describes itself in the dashboard as it does in the catalog" \
    "$(python3 -c "
import json, pathlib, re, os
root = pathlib.Path(os.environ['ROOT'])
said = re.findall(r'Description => \"([^\"]*)\"', (root / 'Jellyfin.Plugin.Inventory/Plugin.cs').read_text(encoding='utf-8'))
said += re.findall(r'^overview: \"([^\"]*)\"', (root / 'build.yaml').read_text(encoding='utf-8'), re.M)
said.append(json.loads((root / 'manifest.json').read_text(encoding='utf-8'))[0]['overview'])
print('ok' if len(said) == 3 and len(set(said)) == 1 else said)")" "ok"

check "the page takes its colors from the theme and sizes nothing by the window" \
    "$(python3 -c "
import pathlib, re, os
html = pathlib.Path(os.environ['ROOT'] + '/Jellyfin.Plugin.Inventory/Configuration/configPage.html').read_text(encoding='utf-8')
style = '\n'.join(re.findall(r'<style[^>]*>(.*?)</style>', html, re.S) + re.findall(r'style=\"([^\"]*)\"', html))
style = re.sub(r'url\(data:[^)]*\)', '', style)
bare = re.sub(r'var\(--jf-[^()]*(?:\([^()]*\))?[^()]*\)', '', style)
loose = re.findall(r'#[0-9a-fA-F]{3,8}\b|\b(?:rgba?|hsla?|hwb|lab|lch|oklab|oklch)\([^)]*\)|[\d.]+[sld]?vh\b', bare)
print('ok' if not loose else loose)")" "ok"

check "the header sticks as a whole, since firefox draws sticky cells low after a wheel scroll" \
    "$(python3 -c "
import pathlib, re, os
html = pathlib.Path(os.environ['ROOT'] + '/Jellyfin.Plugin.Inventory/Configuration/configPage.html').read_text(encoding='utf-8')
sticky = re.findall(r'([^{}]+)\{[^{}]*position:\s*sticky', html)
print('ok' if [s.strip().split()[-1] for s in sticky] == ['thead'] else sticky)")" "ok"
check "no input asks for the upgrade, which throws on one that already carries the class" \
    "$(grep -c 'is="emby-input"' "$ROOT/Jellyfin.Plugin.Inventory/Configuration/configPage.html" || true)" "0"

cp "$ROOT/manifest.json" "$WORK/manifest.json"
released() {
    python3 "$ROOT/.github/scripts/update-manifest.py" --manifest "$WORK/manifest.json" \
        --version 99.9.9.0 --target-abi 12.0.0.0 \
        --source-url https://example.invalid/inventory_99.9.9.0.zip \
        --timestamp 2099-01-01T00:00:00Z "$@"
}
check "a release is written into the manifest ahead of the ones already listed, once however often it is added" \
    "$(released --checksum 0123456789abcdef0123456789abcdef --changelog='- an older note' >/dev/null &&
        released --checksum 0123456789abcdef0123456789abcdef --changelog='- a note that opens with a dash' >/dev/null &&
        python3 -c "
import json, os
kept = json.load(open(os.environ['ROOT'] + '/manifest.json'))[0]['versions']
now = json.load(open(os.environ['WORK'] + '/manifest.json'))[0]['versions']
print('ok' if now[0] == {'version': '99.9.9.0', 'changelog': '- a note that opens with a dash', 'targetAbi': '12.0.0.0',
                         'sourceUrl': 'https://example.invalid/inventory_99.9.9.0.zip',
                         'checksum': '0123456789abcdef0123456789abcdef', 'timestamp': '2099-01-01T00:00:00Z'}
      and now[1:] == kept else now)")" "ok"
check "and notes with windows line ends are written with plain ones" \
    "$(released --checksum 0123456789abcdef0123456789abcdef --changelog="$(printf '%s\r\n%s' '- one' '- two')" >/dev/null &&
        python3 -c "
import json, os
print(repr(json.load(open(os.environ['WORK'] + '/manifest.json'))[0]['versions'][0]['changelog']))")" "'- one\\n- two'"
check "while one whose checksum did not survive the release job is refused" \
    "$(released --checksum '' >/dev/null 2>&1 && echo written || echo refused)" "refused"

if [ "$BUILD" = 1 ]; then
    echo "== build =="
    # Docker would create a missing mount source as root, which the uid the build runs under cannot write to.
    mkdir -p "$WORK/nuget"
    docker run --rm --security-opt label=disable --user "$(id -u):$(id -g)" \
        -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 -e NUGET_PACKAGES=/nuget \
        -v "$ROOT:/src" -v "$WORK/nuget:/nuget" -w /src "$SDK_IMAGE" \
        dotnet build -c Release --nologo
fi

DLL="$ROOT/Jellyfin.Plugin.Inventory/bin/Release/net10.0/Jellyfin.Plugin.Inventory.dll"
[ -f "$DLL" ] || {
    echo "no plugin build at $DLL" >&2
    exit 1
}

echo "== fixtures =="
# The Jellyfin image carries the ffmpeg that produced these, so no second toolchain is needed.
RECIPE=$(
    cat <<'FIXTURES'
        set -e
        FF=/usr/lib/jellyfin-ffmpeg/ffmpeg
        mkdir -p "/media/movies/Blue Harbour (2021)" "/media/movies/Night Signal (2023)" \
                 "/media/movies/=Formula Trap (2024)" \
                 "/media/shows/Harbour Lights (2022)/Season 01" \
                 "/media/shows/Long Run (2020)/Season 01" "/media/shows/Long Run (2020)/Season 02"
        # 24000/1001 is kept as 23.976025, which is not the 23.976 anyone types.
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=24000/1001:duration=20 \
            -f lavfi -i sine=frequency=440:duration=20 \
            -c:v libx264 -preset ultrafast -crf 30 -pix_fmt yuv420p -c:a aac -ac 2 -b:a 128k \
            "/media/movies/Blue Harbour (2021)/Blue Harbour (2021).mkv"
        printf '<movie><genre>Mystery</genre><genre>Drama</genre></movie>\n' \
            > "/media/movies/Blue Harbour (2021)/Blue Harbour (2021).nfo"
        # HDR10 has to go into the bitstream; the muxer-level color flags do not survive here.
        $FF -y -loglevel error -f lavfi -i testsrc2=size=3840x2160:rate=24:duration=15 \
            -f lavfi -i sine=frequency=300:duration=15 \
            -c:v libx265 -preset ultrafast -crf 32 -pix_fmt yuv420p10le \
            -bsf:v hevc_metadata=colour_primaries=9:transfer_characteristics=16:matrix_coefficients=9 \
            -c:a eac3 -ac 6 -b:a 640k \
            "/media/movies/Night Signal (2023)/Night Signal (2023).mkv"
        printf '1\n00:00:00,000 --> 00:00:05,000\nHarbour\n\n' > /tmp/sub.srt
        # The same file into all three, or their sizes stop being equal.
        for e in 01 02 03; do
            $FF -y -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=25:duration=10 \
                -f lavfi -i sine=frequency=600:duration=10 -f lavfi -i sine=frequency=700:duration=10 \
                -i /tmp/sub.srt \
                -map 0:v -map 1:a -map 2:a -map 3:s -c:v libx264 -preset ultrafast -crf 32 -pix_fmt yuv420p \
                -c:a aac -ac 2 -metadata:s:a:0 language=eng -metadata:s:a:1 language=deu \
                -c:s srt -metadata:s:s:0 language=eng \
                "/media/shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E$e.mkv"
        done
        printf '<tvshow><genre>Documentary</genre></tvshow>\n' > "/media/shows/Harbour Lights (2022)/tvshow.nfo"
        printf '<episodedetails><genre>Comedy</genre></episodedetails>\n' \
            > "/media/shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E03.nfo"
        # An extra belongs to the film it sits with, not to a tab of its own.
        mkdir -p "/media/movies/Blue Harbour (2021)/behind the scenes"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=320x240:rate=10:duration=2 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p \
            "/media/movies/Blue Harbour (2021)/behind the scenes/Making Of.mkv"
        # A title a spreadsheet would evaluate rather than print, filmed upright.
        $FF -y -loglevel error -f lavfi -i testsrc2=size=240x320:rate=10:duration=2 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p \
            "/media/movies/=Formula Trap (2024)/=Formula Trap (2024).mkv"
        # Two seasons that differ in codec, so the series aggregates to mixed, and in rate only past the digits anyone reads.
        $FF -y -loglevel error -f lavfi -i testsrc2=size=640x360:rate=24000/1001:duration=4 \
            -f lavfi -i sine=frequency=500:duration=4 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/shows/Long Run (2020)/Season 01/Long Run S01E01.mkv"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=320x180:rate=2997/125:duration=2 \
            -f lavfi -i sine=frequency=500:duration=2 \
            -c:v libx265 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/shows/Long Run (2020)/Season 02/Long Run S02E01.mkv"
        # One episode carries bytes but nothing else, which is what an unreadable file looks like.
        mkdir -p "/media/shows/Patchy (2021)/Season 01"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=640x360:rate=25:duration=6 \
            -f lavfi -i sine=frequency=500:duration=6 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/shows/Patchy (2021)/Season 01/Patchy S01E05.mkv"
        dd if=/dev/zero of="/media/shows/Patchy (2021)/Season 01/Patchy S01E06.mkv" \
            bs=1024 count=2048 status=none
        # A name a spreadsheet has to be protected from, a CSV has to quote and an XML has to escape.
        # Cropped to scope, which leaves a 1080p film shorter than 1080 lines.
        mkdir -p "/media/movies/Ärger, \"Quoted\" & <Mövie> (2018)"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1920x800:rate=10:duration=2 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p \
            "/media/movies/Ärger, \"Quoted\" & <Mövie> (2018)/Ärger, \"Quoted\" & <Mövie> (2018).mkv"
        # The file named after the folder is the film, and the second cut beside it is split in two.
        mkdir -p "/media/movies/Double Cut (2022)"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=640x360:rate=25:duration=5 \
            -f lavfi -i sine=frequency=500:duration=5 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Double Cut (2022)/Double Cut (2022).mkv"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1280x720:rate=25:duration=3 \
            -f lavfi -i sine=frequency=500:duration=3 \
            -c:v libx264 -preset ultrafast -crf 34 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Double Cut (2022)/Double Cut (2022) - 720p - part1.mkv"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1280x720:rate=25:duration=2 \
            -f lavfi -i sine=frequency=500:duration=2 \
            -c:v libx264 -preset ultrafast -crf 34 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Double Cut (2022)/Double Cut (2022) - 720p - part2.mkv"
        # Both at once: a cut split across two files, beside a second cut of the same film.
        mkdir -p "/media/movies/Two Cuts (2019)"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=640x360:rate=25:duration=6 \
            -f lavfi -i sine=frequency=500:duration=6 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Two Cuts (2019)/Two Cuts (2019) - part1.mkv"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=640x360:rate=25:duration=4 \
            -f lavfi -i sine=frequency=500:duration=4 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Two Cuts (2019)/Two Cuts (2019) - part2.mkv"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1280x720:rate=25:duration=6 \
            -f lavfi -i sine=frequency=500:duration=6 \
            -c:v libx264 -preset ultrafast -crf 34 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Two Cuts (2019)/Two Cuts (2019) - Directors Cut.mkv"
        # Jellyfin stacks these into one movie, and only the first part carries its size.
        mkdir -p "/media/movies/Two Part Feature (2019)"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=640x360:rate=25:duration=6 \
            -f lavfi -i sine=frequency=500:duration=6 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Two Part Feature (2019)/Two Part Feature (2019) - part1.mkv"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=640x360:rate=25:duration=4 \
            -f lavfi -i sine=frequency=500:duration=4 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -c:a aac -ac 2 \
            "/media/movies/Two Part Feature (2019)/Two Part Feature (2019) - part2.mkv"
        # A disc folder and an mp4, kept outside the libraries until the run moves them into one.
        mkdir -p "/media/spare/Disc Rip (2001)/VIDEO_TS"
        for n in 1 2 3; do
            $FF -y -loglevel error -f lavfi -i testsrc2=size=720x576:rate=25:duration=2 \
                -f lavfi -i sine=frequency=500:duration=2 \
                -c:v mpeg2video -c:a ac3 -ac 2 -f vob "/media/spare/Disc Rip (2001)/VIDEO_TS/VTS_01_$n.VOB"
        done
        mkdir -p "/media/spare/Disc Rip (2001)/extras"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=320x240:rate=25:duration=1 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p "/media/spare/Disc Rip (2001)/extras/Bonus.mkv"
        mkdir -p "/media/spare/Late Arrival 10 (2025)"
        $FF -y -loglevel error -i "/media/movies/Blue Harbour (2021)/Blue Harbour (2021).mkv" -c copy \
            "/media/spare/Late Arrival 10 (2025)/Late Arrival 10 (2025).mp4"
        mkdir -p "/media/spare/Late Arrival 11 (2025)"
        $FF -y -loglevel error -i "/media/movies/Blue Harbour (2021)/Blue Harbour (2021).mkv" -c copy -f mp4 \
            "/media/spare/Late Arrival 11 (2025)/Late Arrival 11 (2025).m4v"
        # A photo carries no stream, so its size and dimensions have to come off the item.
        mkdir -p /media/photos/Trip
        $FF -y -loglevel error -f lavfi -i testsrc2=size=4032x3024:rate=1:duration=1 \
            -frames:v 1 /media/photos/Trip/Beach.jpg
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1600x1200:rate=1:duration=1 \
            -frames:v 1 /media/photos/Trip/Harbour.jpg
        # Fewer pixels but a larger first digit, so a text sort puts it in the wrong place.
        $FF -y -loglevel error -f lavfi -i testsrc2=size=800x600:rate=1:duration=1 \
            -frames:v 1 /media/photos/Trip/Garden.jpg
        mkdir -p "/media/music/The Fixtures/Test Pattern"
        for n in 1 2; do
            genre=$(echo Ambient Electronic | cut -d' ' -f$n)
            $FF -y -loglevel error -f lavfi -i sine=frequency=$((300 + n * 100)):duration=8 \
                -c:a flac -metadata artist="The Fixtures" -metadata album_artist="Fixture Ensemble" \
                -metadata album="Test Pattern" -metadata genre="$genre" \
                -metadata title="Track $n" -metadata track="$n" -metadata date=2024 \
                "/media/music/The Fixtures/Test Pattern/0$n Track $n.flac"
        done
        # Beside the albums rather than in one, so no row opens to reach it.
        $FF -y -loglevel error -f lavfi -i sine=frequency=800:duration=12 \
            -c:a flac -metadata artist="Nobody" -metadata title="Loose Single" \
            "/media/music/Loose Single.flac"
        # A book in three files, two alone in folders jellyfin keeps no item for, one on two discs and one filed loose.
        mkdir -p "/media/audiobooks/Ada Author/Long Book (2020)" "/media/audiobooks/Ada Author/Short Story" \
                 "/media/audiobooks/Ada Author/Second Story" "/media/audiobooks/Ada Author/Disc Book/CD1" \
                 "/media/audiobooks/Ada Author/Disc Book/CD2"
        for n in 1 2 3; do
            $FF -y -loglevel error -f lavfi -i sine=frequency=$((200 + n * 50)):duration=6 \
                -c:a libmp3lame -b:a 64k -metadata album="The Long Book" -metadata album_artist="Ada Author" \
                -metadata artist="Ada Author" -metadata composer="Nick Narrator" -metadata genre="Mystery" \
                -metadata title="Part $n" -metadata track="$n" -metadata date=2020 \
                "/media/audiobooks/Ada Author/Long Book (2020)/0$n.mp3"
        done
        $FF -y -loglevel error -f lavfi -i sine=frequency=500:duration=4 \
            -c:a aac -b:a 64k -metadata album="A Short Story" -metadata artist="Ada Author" \
            -metadata title="Track 1" "/media/audiobooks/Ada Author/Short Story/Short Story.m4b"
        $FF -y -loglevel error -f lavfi -i sine=frequency=550:duration=4 \
            -c:a aac -b:a 64k -metadata album="A Second Story" -metadata artist="Ada Author" \
            -metadata title="Track 1" "/media/audiobooks/Ada Author/Second Story/Second Story.m4b"
        # Numbered from one on each disc, so only the folders tell the discs apart.
        for part in 1/1 1/2 2/1; do
            $FF -y -loglevel error -f lavfi -i sine=frequency=$((300 + ${part%/*} * 100 + ${part#*/} * 10)):duration=3 \
                -c:a libmp3lame -b:a 64k -metadata album="The Disc Book" -metadata artist="Ada Author" \
                -metadata title="Disc ${part%/*} Part ${part#*/}" -metadata track="${part#*/}" \
                "/media/audiobooks/Ada Author/Disc Book/CD${part%/*}/0${part#*/}.mp3"
        done
        $FF -y -loglevel error -f lavfi -i sine=frequency=600:duration=4 \
            -c:a libmp3lame -b:a 64k -metadata artist="Bo Writer" -metadata title="Loose Tale" \
            "/media/audiobooks/Loose Tale.mp3"
        mkdir -p /media/spare
        $FF -y -loglevel error -f lavfi -i sine=frequency=650:duration=4 -c:a aac "/media/spare/Radio Play (2003).mkv"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=25:duration=2 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p -flags +ilme+ildct -x264opts interlaced=1 \
            "/media/spare/Field Order S01E02.mkv"
        # Dolby Vision once make-dovi.py has marked it, which needs the colors of HDR10 underneath.
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=24:duration=1 \
            -c:v libx265 -preset ultrafast -crf 40 -pix_fmt yuv420p10le -x265-params log-level=error \
            -bsf:v hevc_metadata=colour_primaries=9:transfer_characteristics=16:matrix_coefficients=9 -tag:v hvc1 \
            "/media/spare/Field Order S01E03.mp4"
        $FF -y -loglevel error -f lavfi -i testsrc2=size=1920x1080:rate=24:duration=1 \
            -c:v libx265 -preset ultrafast -crf 40 -pix_fmt yuv420p10le -x265-params log-level=error \
            -bsf:v hevc_metadata=colour_primaries=9:transfer_characteristics=18:matrix_coefficients=9 -tag:v hvc1 \
            "/media/spare/Field Order S01E04.mp4"
        cp "/media/spare/Field Order S01E03.mp4" "/media/spare/Field Order S01E05.mp4"
        $FF -y -loglevel error -f lavfi -i color=size=64x64:rate=1/3600:duration=90000 \
            -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p "/media/spare/Overnight Feed S01E01.mkv"
        for spelled in 1/ger/eng/spa 2/de/en/es 3/German/English/Spanish 4/de-DE/en-US/es-ES 5/Deutsch/English/Español; do
            n=${spelled%%/*} spelled=${spelled#*/}
            german=${spelled%%/*} spelled=${spelled#*/}
            $FF -y -loglevel error -f lavfi -i testsrc2=size=320x180:rate=10:duration=2 \
                -f lavfi -i sine=frequency=600:duration=2 -f lavfi -i sine=frequency=700:duration=2 -i /tmp/sub.srt \
                -map 0:v -map 1:a -map 2:a -map 3:s -map 3:s -map 3:s -map 3:s -c:v libx264 -preset ultrafast -crf 40 -pix_fmt yuv420p \
                -c:a aac -ac 2 -metadata:s:a:0 language=$german -metadata:s:a:1 language=${spelled%/*} \
                -c:s srt -metadata:s:s:0 language=$german -metadata:s:s:1 language=Elvish \
                -metadata:s:s:2 language=${spelled#*/} -metadata:s:s:3 language=pt-BR \
                "/media/spare/Spelled Out S01E0$n.mkv"
        done
FIXTURES
)
BOOK_TITLE="The Fixture Manual"
BOOK_AUTHOR="A. Tester"
# A second library of the same kind, so a row has to name the one it is really in.
SHELF_TITLE="The Second Shelf"
# Stamped with what produced them, so editing any of it rebuilds instead of silently reusing.
STAMP=$(printf '%s\n%s\n%s\n%s\n%s' "$RECIPE" "$BOOK_TITLE" "$BOOK_AUTHOR" "$SHELF_TITLE" "$IMAGE" |
    cat - "$ROOT/tests/make-book.py" "$ROOT/tests/make-dovi.py" | md5sum | cut -d' ' -f1)

if [ "$(cat "$WORK/media/.complete" 2>/dev/null || true)" != "$STAMP" ]; then
    rm -rf "${WORK:?}/media"
    mkdir -p "$WORK/media/books" "$WORK/media/shelf"
    python3 "$ROOT/tests/make-book.py" "$WORK/media/books/$BOOK_TITLE.epub" \
        "$BOOK_TITLE" "$BOOK_AUTHOR"
    python3 "$ROOT/tests/make-book.py" "$WORK/media/shelf/$SHELF_TITLE.epub" \
        "$SHELF_TITLE" "$BOOK_AUTHOR"
    docker run --rm --init --security-opt label=disable --user "$(id -u):$(id -g)" \
        -v "$WORK/media:/media" --entrypoint /bin/sh "$IMAGE" -c "$RECIPE"
    python3 "$ROOT/tests/make-dovi.py" "$WORK/media/spare/Field Order S01E03.mp4"
    python3 "$ROOT/tests/make-dovi.py" "$WORK/media/spare/Field Order S01E04.mp4" 8 4
    python3 "$ROOT/tests/make-dovi.py" "$WORK/media/spare/Field Order S01E05.mp4" 5 0
    # Written last, so an interrupted run does not leave half a set that looks complete.
    printf '%s' "$STAMP" >"$WORK/media/.complete"
fi

# Left behind by the growing-library check, and it would throw off this run's counts.
rm -rf "${WORK:?}/media/movies/Late Arrival 2 (2025)" "${WORK:?}/media/movies/Late Arrival 10 (2025)" \
    "${WORK:?}/media/movies/Late Arrival 11 (2025)" "${WORK:?}/media/movies/Disc Rip (2001)" "${WORK:?}/media/copies" \
    "${WORK:?}/media/movies/Late Cut (2025)" "${WORK:?}/media/movies/Late Stream (2025)" \
    "${WORK:?}/media/shows/Twin Cut (2024)" "${WORK:?}/media/shows/Long Run Again (2020)" "${WORK:?}/media/musicvideos" \
    "${WORK:?}/media/photos/Harbour Walk.mkv" "${WORK:?}/media/photos/Quay Walk.mkv" "${WORK:?}/media/movies/Radio Play (2003)" \
    "${WORK:?}/media/shows/Spelled Out (2021)"

echo "== start =="
docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
rm -rf "${WORK:?}/config" "${WORK:?}/cache"
mkdir -p "$WORK/config/plugins/Inventory" "$WORK/cache"
cp "$DLL" "$ROOT/.github/assets/thumb.png" "$WORK/config/plugins/Inventory/"
python3 "$ROOT/.github/scripts/make-meta.py" --version 9.9.9.0 --root "$ROOT" \
    --out "$WORK/config/plugins/Inventory/meta.json" >/dev/null
# Runs under the caller's uid so a later run can clear the config it writes.
docker run -d --name "$CONTAINER" --security-opt label=disable \
    --user "$(id -u):$(id -g)" \
    -p "127.0.0.1:$PORT:8096" \
    -v "$WORK/config:/config" -v "$WORK/cache:/cache" -v "$WORK/media:/media:ro" \
    "$IMAGE" >/dev/null

CLIENT='Authorization: MediaBrowser Client="test", Device="cli", DeviceId="inventory-test", Version="1.0.0"'
JSON='Content-Type: application/json'
BASE="http://localhost:$PORT"

# The port answers before the server is ready to serve, so wait on the endpoint the setup below uses.
printf 'waiting for startup'
i=0
until curl -sf --max-time 10 "$BASE/Startup/Configuration" -H "$CLIENT" >/dev/null 2>&1; do
    i=$((i + 1))
    [ "$i" -gt 90 ] && {
        echo
        echo "server did not come up" >&2
        docker logs "$CONTAINER" 2>&1 | tail -20
        exit 1
    }
    printf '.'
    sleep 2
done
echo

docker logs "$CONTAINER" 2>&1 | grep -q "Loaded plugin: Inventory 9.9.9.0" ||
    {
        echo "plugin was not loaded under its own version" >&2
        docker logs "$CONTAINER" 2>&1 | grep -i inventory
        exit 1
    }

echo "== setup =="
curl -sf -X POST "$BASE/Startup/Configuration" -H "$JSON" -H "$CLIENT" \
    -d '{"UICulture":"en-US","MetadataCountryCode":"US","PreferredMetadataLanguage":"en"}' >/dev/null || refused "Startup/Configuration"
curl -sf "$BASE/Startup/User" -H "$CLIENT" >/dev/null || refused "Startup/User" GET
curl -sf -X POST "$BASE/Startup/User" -H "$JSON" -H "$CLIENT" \
    -d '{"Name":"admin","Password":"inventorytest"}' >/dev/null || refused "Startup/User"
curl -sf -X POST "$BASE/Startup/RemoteAccess" -H "$JSON" -H "$CLIENT" \
    -d '{"EnableRemoteAccess":true,"EnableAutomaticPortMapping":false}' >/dev/null || refused "Startup/RemoteAccess"
curl -sf -X POST "$BASE/Startup/Complete" -H "$CLIENT" >/dev/null || refused "Startup/Complete"
AUTH=$(curl -sf -X POST "$BASE/Users/AuthenticateByName" -H "$JSON" -H "$CLIENT" \
    -d '{"Username":"admin","Pw":"inventorytest"}')
TOKEN=$(printf '%s\n' "$AUTH" | field "json.load(sys.stdin)['AccessToken']")
USER_ID=$(printf '%s\n' "$AUTH" | field "json.load(sys.stdin)['User']['Id']")
case "$TOKEN" in
"" | "<unparseable>")
    echo "could not sign in: $AUTH" >&2
    exit 1
    ;;
esac

# The fixture names match real films and series, so a metadata lookup renames them mid-run.
OFFLINE=$(python3 -c "
import json
kinds = ['Movie', 'Series', 'Season', 'Episode', 'MusicArtist', 'MusicAlbum', 'Audio',
         'Book', 'Photo', 'PhotoAlbum', 'Video', 'MusicVideo', 'BoxSet', 'Trailer']
print(json.dumps({'LibraryOptions': {'TypeOptions': [
    {'Type': k, 'MetadataFetchers': [], 'MetadataFetcherOrder': [],
     'ImageFetchers': [], 'ImageFetcherOrder': []} for k in kinds]}}))")

# A scan running while Jellyfin adds a library reads the new one before its options are saved, and
# looks its items up online. So libraries are added while none runs, and scanned afterwards.
settled() {
    i=0
    until api 'ScheduledTasks' | field "[t['State'] for t in json.load(sys.stdin) if t['Key'] == 'RefreshLibrary'][0]" | grep -qx Idle ||
        [ "$i" -gt 60 ]; do
        i=$((i + 1))
        sleep 1
    done
}
settled
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Movies&collectionType=movies&paths=/media/movies&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Movies"
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Shows&collectionType=tvshows&paths=/media/shows&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Shows"
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Music&collectionType=music&paths=/media/music&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Music"
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Books&collectionType=books&paths=/media/books&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Books"
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Shelf&collectionType=books&paths=/media/shelf&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Shelf"
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Audiobooks&collectionType=books&paths=/media/audiobooks&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Audiobooks"
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Photos&collectionType=homevideos&paths=/media/photos&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Photos"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"

# A refresh does not always start a scan, so nudge it while waiting.
# Counted per tab rather than summed, or a half finished scan reaches the same total.
printf 'waiting for the scan'
i=0
until [ "$(api 'Inventory/Schema' | field "
(lambda have: 'ok' if all(have.get(k) == v for k, v in
                          {'Movie': 7, 'Series': 3, 'MusicAlbum': 3, 'Book': 2, 'AudioBook': 5, 'Photo': 3}.items()) else have)(
    {t['MediaType']: t['Count'] for t in json.load(sys.stdin)['MediaTypes']})")" = "ok" ]; do
    i=$((i + 1))
    [ "$i" -gt 60 ] && {
        echo
        echo "library did not settle" >&2
        api 'Inventory/Schema'
        exit 1
    }
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    printf '.'
    sleep 3
done
echo

# Items appear before Jellyfin has probed them, and a row without streams would fail the
# codec checks for the wrong reason.
printf 'waiting for the media analysis'
i=0
until [ "$(api 'Inventory/Items?mediaType=MusicAlbum' | field "','.join(sorted({r['Values'].get('audioCodec') or '' for r in json.load(sys.stdin)['Rows']}))")" = "flac" ] &&
    [ "$(api 'Inventory/Items?mediaType=Movie' |
        field "all(r['Values'].get('videoCodec') for r in json.load(sys.stdin)['Rows'])")" = "True" ] &&
    [ "$(api 'Inventory/Items?mediaType=AudioBook&level=AudioBook&columnLevel=MusicAlbum' |
        field "(lambda rows: len(rows) == 9 and all(r['Values'].get('audioCodec') for r in rows))(json.load(sys.stdin)['Rows'])")" = "True" ] &&
    [ "$(api 'Inventory/Items?mediaType=Series&level=Episode' |
        field "all(r['Values'].get('videoCodec') for r in json.load(sys.stdin)['Rows']
                     if r['Values']['name'] != 'Patchy S01E06')")" = "True" ]; do
    i=$((i + 1))
    [ "$i" -gt 60 ] && {
        echo
        echo "media was never analyzed" >&2
        api 'Inventory/Items?mediaType=MusicAlbum'
        exit 1
    }
    [ $((i % 5)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    printf '.'
    sleep 3
done
echo

echo "== checks =="
check "the plugin serves the image its meta.json names" \
    "$(curl -s --max-time 30 -o /dev/null -w '%{http_code} %{content_type}' \
        "$BASE/Plugins/$(field "json.load(open('$WORK/config/plugins/Inventory/meta.json'))['guid']" </dev/null)/9.9.9.0/Image")" \
    "200 image/png"
SCHEMA=$(api 'Inventory/Schema')
check "movie count" \
    "$(printf '%s\n' "$SCHEMA" | field "[t['Count'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Movie'][0]")" "7"
check "seasons and episodes are not tabs of their own" \
    "$(printf '%s\n' "$SCHEMA" | field "','.join(t['MediaType'] for t in json.load(sys.stdin)['MediaTypes'])")" "Movie,Series,MusicAlbum,Book,AudioBook,Photo"
check "music is counted in tracks, the one filed loose among them" \
    "$(printf '%s\n' "$SCHEMA" | field "[t['Count'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='MusicAlbum'][0]")" "3"
check "an album breaks down into its tracks" \
    "$(printf '%s\n' "$SCHEMA" | field "','.join(l['Level'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='MusicAlbum' for l in t['Levels'])")" "MusicAlbum,Audio"
check "a book has no level below it" \
    "$(printf '%s\n' "$SCHEMA" | field "len([l for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Book' for l in t['Levels']])")" "1"
check "series offers its three levels" \
    "$(printf '%s\n' "$SCHEMA" | field "','.join(l['Level'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Series' for l in t['Levels'])")" "Series,Season,Episode"
check "a tab of films kept in several versions has a level for them, named in the caller's language" \
    "$(printf '%s\n' "$SCHEMA" | field "','.join(l['Level'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Movie' for l in t['Levels'])")/$(api 'Inventory/Schema?culture=de' |
        field "[l['Label'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Movie' for l in t['Levels']][-1]")" "Movie,Version/Versionen"
check "columns are offered" \
    "$(printf '%s\n' "$SCHEMA" | field "len(json.load(sys.stdin)['Columns']) > 30")" "True"
check "an extra sitting beside a film is not an item of its own" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Making' | field "json.load(sys.stdin)['TotalCount']")" "0"
FEATURE=$(wc -c <"$WORK/media/movies/Blue Harbour (2021)/Blue Harbour (2021).mkv")
check "and its bytes are not added to the film it sits with" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Blue%20Harbour' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['size']")" "$FEATURE"
check "a movie table starts with the columns it was given" \
    "$(api 'Inventory/Items?mediaType=Movie&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" \
    "name,year,size,duration,sizePerHour,totalBitrate,videoCodec,resolution,videoRange,audioCodec,audioLayout"
check "and a track table with its own" \
    "$(api 'Inventory/Items?mediaType=MusicAlbum&level=Audio&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" \
    "name,artists,year,size,duration,totalBitrate,audioCodec,audioChannels,audioSampleRate"
check "and the books and the files of an audiobook with theirs" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")/$(api 'Inventory/Items?mediaType=AudioBook&level=AudioBook&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" \
    "name,authors,narrators,year,children,size,duration,sizePerHour,container/name,year,library,size,duration,sizePerHour,container"
check "a sort column that names nothing is refused rather than quietly ignored" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Movie&sortBy=siez" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "while asking for no sort at all is how the table loads" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Movie&sortBy=" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "200"
check "every column has a caption rather than falling back to its key" \
    "$(printf '%s\n' "$SCHEMA" | field "all(not c['Label'].startswith('column.') and not c['Group'].startswith('group.') for c in json.load(sys.stdin)['Columns'])")" "True"
check "the schema names the tabs a column can have a value in" \
    "$(printf '%s\n' "$SCHEMA" | field "' '.join('%s=%s' % (c['Key'], ','.join(c['MediaTypes'])) for c in json.load(sys.stdin)['Columns'] if c['Key'] in ('name', 'series', 'playlists', 'artists', 'duplicates', 'videoCodec', 'height', 'audioCodec'))")" \
    "name=Movie,Series,MusicAlbum,MusicVideo,Video,Book,AudioBook,Photo series=Series playlists=Movie,Series,MusicAlbum,MusicVideo,Video,AudioBook artists=MusicAlbum,MusicVideo duplicates=Movie,Series,MusicAlbum,MusicVideo,Video videoCodec=Movie,Series,MusicVideo,Video height=Movie,Series,MusicVideo,Video,Photo audioCodec=Movie,Series,MusicAlbum,MusicVideo,Video,AudioBook"

# Rows are addressed by name: which row comes first is not something the API promises.
named() { field "[r['Values']['$2'] for r in json.load(sys.stdin)['Rows'] if r['Values'].get('name')=='$1'][0]"; }
identify() { field "[r['Id'] for r in json.load(sys.stdin)['Rows'] if r['Values'].get('name')=='$1'][0]"; }
filtered() { python3 -c "import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1]))" "$1"; }

# The second and third arguments name another user, for the counts that span all of them.
play() {
    curl -sf -X POST "$BASE/UserPlayedItems/$1" \
        -H "Authorization: MediaBrowser Token=\"${2:-$TOKEN}\"" -H "$JSON" -d '{}' >/dev/null 2>&1 ||
        curl -sf -X POST "$BASE/Users/${3:-$USER_ID}/PlayedItems/$1" \
            -H "Authorization: MediaBrowser Token=\"${2:-$TOKEN}\"" -H "$JSON" -d '{}' >/dev/null 2>&1 ||
        {
            echo "neither played endpoint answered; jellyfin may have renamed it" >&2
            exit 1
        }
}

MOVIES=$(api 'Inventory/Items?mediaType=Movie&sortBy=size&descending=true')
check "sorted by size" \
    "$(printf '%s\n' "$MOVIES" | field "json.load(sys.stdin)['Rows'][0]['Values']['name']")" "Blue Harbour (2021)"
check "empty cells stay at the end ascending" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=audioCodec' |
        field "(lambda rows: all('audioCodec' in r['Values'] for r in rows) and rows[-1]['Values']['audioCodec'] is None)(json.load(sys.stdin)['Rows'])")" "True"
check "and at the end descending too, rather than being turned around with the values" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=audioCodec&descending=true' |
        field "(lambda rows: all('audioCodec' in r['Values'] for r in rows) and rows[-1]['Values']['audioCodec'] is None)(json.load(sys.stdin)['Rows'])")" "True"
check "hdr10 is read from the stream" \
    "$(printf '%s\n' "$MOVIES" | field "[r['Values']['videoRange'] for r in json.load(sys.stdin)['Rows'] if r['Values']['videoCodec']=='hevc'][0]")" "HDR10"
check "size per hour follows size and runtime" \
    "$(printf '%s\n' "$MOVIES" | field "(lambda v: round(v['sizePerHour']) == round(v['size'] / v['duration'] * 3600))(json.load(sys.stdin)['Rows'][0]['Values'])")" "True"
PARTS=$(cat "$WORK/media/movies/Two Part Feature (2019)"/*.mkv | wc -c)
check "a film split across two files reports the bytes of both" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Two%20Part' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['size']")" "$PARTS"
check "and the runtime of both" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Two%20Part' |
        field "round(json.load(sys.stdin)['Rows'][0]['Values']['duration'])")" "10"
VERSIONS=$(cat "$WORK/media/movies/Double Cut (2022)"/*.mkv | wc -c)
check "a film kept in a second cut that is split in two reports every file of both" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Double%20Cut' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['size']")" "$VERSIONS"
check "and the runtime of one cut, since both are the same film" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Double%20Cut' |
        field "round(json.load(sys.stdin)['Rows'][0]['Values']['duration'])")" "5"
CUTS=$(cat "$WORK/media/movies/Two Cuts (2019)"/*.mkv | wc -c)
check "and so does one whose own cut is the split one" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Two%20Cuts' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['size']")" "$CUTS"
check "and runs as long as the cut it was measured from" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Two%20Cuts' |
        field "round(json.load(sys.stdin)['Rows'][0]['Values']['duration'])")" "10"
check "a film in several cuts takes its rate from the cuts rather than from bytes and a runtime that measure different files, and reads as mixed where they differ" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Double%20Cut' |
        field "(lambda v: '%s/%s/%s' % (v['sizePerHour'], v['totalBitrate'], v['videoCodec']))(json.load(sys.stdin)['Rows'][0]['Values'])")" "Mixed/Mixed/h264"
curl -sf -X POST "$BASE/Inventory/Columns?level=Video" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","children","size","duration","sizePerHour","totalBitrate","resolution","quality","videoCodec","library","path"]' >/dev/null || refused "Inventory/Columns?level=Video"
DOUBLE=$(api 'Inventory/Items?mediaType=Movie' | identify 'Double Cut (2022)')
check "and its path, which differs between them, reads as mixed" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video' | named 'Double Cut (2022)' path)" "Mixed"
CUTS_OF=$(api "Inventory/Items?mediaType=Movie&level=Version&parentIds=$DOUBLE&columnLevel=Video")
check "a film kept in two cuts opens to them, counts them, holds the resolution they differ in mixed and the lowest of their qualities with a plus" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video' | field "(lambda r: '%s/%s/%s/%s' % (r['Expandable'], r['Values']['children'], r['Values']['resolution'], r['Values']['quality']))([r for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Double Cut (2022)'][0])")" \
    "True/2/Mixed/360p+"
check "each cut is named after the film and what its file adds, the one it plays by default first" \
    "$(printf '%s\n' "$CUTS_OF" | field "'|'.join(r['Values']['name'] for r in json.load(sys.stdin)['Rows'])")/$(api "Inventory/Items?mediaType=Movie&level=Version&parentIds=$(api 'Inventory/Items?mediaType=Movie' | identify 'Two Cuts (2019)')&columnLevel=Video" |
        field "'|'.join(r['Values']['name'] for r in json.load(sys.stdin)['Rows'])")" \
    "Double Cut (2022)|Double Cut (2022) - 720p/Two Cuts (2019)|Two Cuts (2019) - Directors Cut"
check "and weighs its own files, a split one both of its parts, at a rate of its own" \
    "$(printf '%s\n' "$CUTS_OF" | field "'/'.join('%s:%s' % (r['Values']['size'], round(r['Values']['sizePerHour']) == round(r['Values']['size'] / r['Values']['duration'] * 3600)) for r in json.load(sys.stdin)['Rows'])")" \
    "$(wc -c <"$WORK/media/movies/Double Cut (2022)/Double Cut (2022).mkv" | tr -d ' '):True/$(cat "$WORK/media/movies/Double Cut (2022)"/*720p*.mkv | wc -c | tr -d ' '):True"
check "the level of versions lists every file once, a film kept in one as itself, and weighs what the films do" \
    "$(api 'Inventory/Items?mediaType=Movie&level=Version' | field "(lambda d: '%s/%s' % (d['TotalCount'], d['TotalSize']))(json.load(sys.stdin))")" \
    "9/$(api 'Inventory/Items?mediaType=Movie' | field "json.load(sys.stdin)['TotalSize']")"
check "so a filter there finds the cut that a mixed film hides" \
    "$(api "Inventory/Items?mediaType=Movie&level=Version&filters=$(filtered '[{"column":"quality","op":"eq","value":"720p"}]')" |
        field "','.join(sorted(r['Values']['name'] for r in json.load(sys.stdin)['Rows']))")/$(api \
            "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"eq","value":"720p"}]')" | field "json.load(sys.stdin)['TotalCount']")" \
    "Double Cut (2022) - 720p,Two Cuts (2019) - Directors Cut/0"
check "a search from the top finds a film and its cuts, and weighs them once" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Double%20Cut' | field "(lambda d: '%s/%s' % (d['TotalCount'], d['TotalSize']))(json.load(sys.stdin))")" "3/$VERSIONS"
check "and one that only the name of a cut meets counts that cut" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Cut%20(2022)%20-%20720' | field "(lambda d: '%s/%s' % (d['TotalCount'], d['TotalSize']))(json.load(sys.stdin))")" \
    "1/$(cat "$WORK/media/movies/Double Cut (2022)"/*720p*.mkv | wc -c | tr -d ' ')"
check "the level of versions is refused on a tab whose items come in one file" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=MusicAlbum&level=Version" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "the totals line adds up the runtimes it is showing" \
    "$(printf '%s\n' "$MOVIES" | field "(lambda d: round(d['TotalDuration']) == round(sum(r['Values']['duration'] or 0 for r in d['Rows'])))(json.load(sys.stdin))")" "True"
check "and that runtime is not zero" \
    "$(printf '%s\n' "$MOVIES" | field "json.load(sys.stdin)['TotalDuration'] > 0")" "True"
check "and is rounded to the digits the rows carry" \
    "$(api 'Inventory/Items?mediaType=Series&limit=1' | field "(lambda t: t == round(t, 3))(json.load(sys.stdin)['TotalDuration'])")" "True"
check "a movie kept in one file cannot be expanded" \
    "$(printf '%s\n' "$MOVIES" | field "json.load(sys.stdin)['Rows'][0]['Expandable']")" "False"
check "a bitrate is the bytes of a file over its runtime, counted in bits" \
    "$(printf '%s\n' "$MOVIES" | field "(lambda v: v['totalBitrate'] == int(v['size'] * 8 / v['duration']))([r['Values'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Blue Harbour (2021)'][0])")" "True"
check "a page of no rows is answered with one rather than with none" \
    "$(api 'Inventory/Items?mediaType=Movie&limit=0' | field "len(json.load(sys.stdin)['Rows'])")" "1"
check "a page behind the last one is empty and still counts every row, which the page falls back on" \
    "$(api 'Inventory/Items?mediaType=Movie&startIndex=100' | field "(lambda d: '%s/%s' % (len(d['Rows']), d['TotalCount']))(json.load(sys.stdin))")" "0/7"
check "a level of another tab is refused" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Movie&level=Episode" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
curl -sf -X POST "$BASE/Inventory/Columns?level=Video" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["size","name"]' >/dev/null || refused "Inventory/Columns?level=Video"
check "a table asked for no order is sorted by its first column" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video&sortBy=' |
        field "(lambda sizes: sizes == sorted(sizes))([r['Values']['size'] for r in json.load(sys.stdin)['Rows']])")" "True"
# A level no fixture fills, so its selection can be set without moving a table checked elsewhere.
curl -sf -X POST "$BASE/Inventory/Columns?level=Video" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","videoProfile","frameRate","bitDepth","pixelFormat","interlaced","audioLayout","audioChannels","audioSampleRate","audioBitrate","dateAdded"]' >/dev/null || refused "Inventory/Columns?level=Video"
STREAMS=$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video')
check "what ffprobe says of a stream is what its row says" \
    "$(printf '%s\n' "$STREAMS" | field "(lambda v: '|'.join(str(v[k]) for k in ('videoProfile', 'frameRate', 'bitDepth', 'pixelFormat', 'interlaced', 'audioLayout', 'audioChannels', 'audioSampleRate')))([r['Values'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Night Signal (2023)'][0])")" \
    "Main 10|24|10|yuv420p10le|False|5.1|6|44100"
check "and the audio bitrate is the one the track was encoded at" \
    "$(printf '%s\n' "$STREAMS" | field "round([r['Values']['audioBitrate'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Night Signal (2023)'][0] / 10000)")" "64"
check "a film at 24000/1001 runs at that rate, not at the 1000 its time base reads as" \
    "$(printf '%s\n' "$STREAMS" | field "round([r['Values']['frameRate'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Blue Harbour (2021)'][0], 3)")" "23.976"
check "paging returns the next rows, not the same ones" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=name&limit=1&startIndex=1' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['name']")" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=name&limit=2' |
        field "json.load(sys.stdin)['Rows'][1]['Values']['name']")"

curl -sf -X POST "$BASE/Inventory/Columns?level=Series" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","children","size","duration","totalBitrate","sizePerHour","height","videoCodec","audioTracks","videoBitrate","subtitleTracks","subtitleLanguages","played","lastPlayed","playCount"]' >/dev/null || refused "Inventory/Columns?level=Series"
SERIES=$(api 'Inventory/Items?mediaType=Series')
check "series totals its episodes" \
    "$(printf '%s\n' "$SERIES" | named 'Harbour Lights' children)" "3"
HARBOUR=$(cat "$WORK/media/shows/Harbour Lights (2022)/Season 01"/*.mkv | wc -c)
check "a series weighs what its episodes weigh on disk" \
    "$(printf '%s\n' "$SERIES" | named 'Harbour Lights' size)" "$HARBOUR"
check "and runs as long as they do" \
    "$(printf '%s\n' "$SERIES" | field "round([r['Values']['duration'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Harbour Lights'][0])")" "30"
check "series inherits the common codec" \
    "$(printf '%s\n' "$SERIES" | named 'Harbour Lights' videoCodec)" "h264"
check "a series whose episodes differ reports them as mixed, in the caller's language" \
    "$(api 'Inventory/Items?mediaType=Series&culture=de' | named 'Long Run' videoCodec)" "Gemischt"
check "a series totals across its seasons rather than per season" \
    "$(printf '%s\n' "$SERIES" | named 'Long Run' children)" "2"
check "series can be expanded" \
    "$(printf '%s\n' "$SERIES" | field "[r['Expandable'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Harbour Lights'][0]")" "True"
check "a folder row aggregates the stream counts of its children" \
    "$(printf '%s\n' "$SERIES" | named 'Harbour Lights' audioTracks)" "2"
check "a folder row aggregates the subtitles of its children, by count and by language" \
    "$(printf '%s\n' "$SERIES" | field "(lambda v: '%s/%s' % (v['subtitleTracks'], v['subtitleLanguages']))([r['Values'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Harbour Lights'][0])")" "1/eng"
check "a folder row aggregates the video bitrate of its children" \
    "$(printf '%s\n' "$SERIES" | field "[r['Values']['videoBitrate'] is not None for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Harbour Lights'][0]")" "True"
check "and takes its own bitrate from the bytes and the runtime it adds up" \
    "$(printf '%s\n' "$SERIES" | field "(lambda v: v['totalBitrate'] == int(v['size'] * 8 / v['duration']))([r['Values'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Harbour Lights'][0])")" "True"
curl -sf -X POST "$BASE/Inventory/Columns?level=MusicVideo" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","series","container","videoCodec","videoProfile","resolution","quality","height","videoBitrate","frameRate","bitDepth","videoRange","dolbyVision","pixelFormat","interlaced","audioCodec","audioLayout","audioChannels","audioBitrate","audioSampleRate","spatialAudio","audioTracks","audioLanguages","subtitleTracks","subtitleLanguages"]' \
    >/dev/null || refused "Inventory/Columns?level=MusicVideo"
api 'Inventory/Items?mediaType=Series&columnLevel=MusicVideo' >"$WORK/folders.json"
api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=MusicVideo' >"$WORK/leaves.json"
check "every column of a series is the value all its episodes share, mixed where they differ, empty where none has one, and its quality the lowest of theirs with a plus" \
    "$(python3 -c "
import json
folders = json.load(open('$WORK/folders.json'))['Rows']
leaves = [r['Values'] for r in json.load(open('$WORK/leaves.json'))['Rows']]
word = lambda v: None if v is None else str(v).lower()
order = '144p 240p 360p 384p 404p 480p 540p 576p 720p 1080p 1440p 4K 8K'.split()
wrong = []
for folder in folders:
    below = [v for v in leaves if v['series'] == folder['Values']['name']]
    for key, got in folder['Values'].items():
        if key in ('name', 'series'):
            continue
        present = [v[key] for v in below if v[key] is not None]
        agreed = len({word(v) for v in present}) == 1 and len(present) == len(below)
        want = None if not present else (present[0] if agreed else 'Mixed')
        if key == 'quality' and want == 'Mixed' and len(present) == len(below):
            want = min(present, key=order.index) + '+'
        if word(got) != word(want):
            wrong.append((folder['Values']['name'], key, got, want))
print('ok' if folders and below and not wrong else wrong)")" "ok"

check "a rate that differs between episodes only past the digits the table shows is one rate, not mixed" \
    "$(field "[r['Values']['frameRate'] for r in json.load(open('$WORK/folders.json'))['Rows'] if r['Values']['name']=='Long Run'][0]" </dev/null)" "23.976"

SERIES_ID=$(printf '%s\n' "$SERIES" | identify 'Harbour Lights')
SEASONS=$(api "Inventory/Items?mediaType=Series&level=Season&parentIds=$SERIES_ID")
check "expanding a series yields its season" \
    "$(printf '%s\n' "$SEASONS" | field "json.load(sys.stdin)['TotalCount']")" "1"
SEASON_ID=$(printf '%s\n' "$SEASONS" | field "json.load(sys.stdin)['Rows'][0]['Id']")
EPISODES=$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID")
check "expanding a season yields its episodes" \
    "$(printf '%s\n' "$EPISODES" | field "json.load(sys.stdin)['TotalCount']")" "3"
check "an episode cannot be expanded" \
    "$(printf '%s\n' "$EPISODES" | field "json.load(sys.stdin)['Rows'][0]['Expandable']")" "False"
# The three episodes weigh the same, so nothing but the tie break decides their order.
check "episodes of equal size come back in episode order" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID&sortBy=size" |
        field "','.join(r['Values']['name'][-3:] for r in json.load(sys.stdin)['Rows'])")" "E01,E02,E03"
check "and reversing the column does not shuffle them" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID&sortBy=size&descending=true" |
        field "','.join(r['Values']['name'][-3:] for r in json.load(sys.stdin)['Rows'])")" "E01,E02,E03"
# Sorted by the parent table's first column, a renamed episode would leave its place.
EPISODE_ID=$(printf '%s\n' "$EPISODES" | field "json.load(sys.stdin)['Rows'][-1]['Id']")
curl -sf "$BASE/Items/$EPISODE_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -o "$WORK/episode.json" ||
    refused "Items/$EPISODE_ID" GET
RENAMED=$(printf 'Aaa Renamed Episode\314\201')
python3 -c "
import json
item = json.load(open('$WORK/episode.json'))
item['Name'] = 'Aaa Renamed Episode\u0301'
json.dump(item, open('$WORK/episode-renamed.json', 'w'))"
curl -sf -X POST "$BASE/Items/$EPISODE_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d @"$WORK/episode-renamed.json" >/dev/null || refused "Items/$EPISODE_ID"
i=0
until [ "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID&sortBy=name" |
    field "json.load(sys.stdin)['Rows'][0]['Values']['name']")" = "$RENAMED" ] || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
check "a search finds a name that no path holds, typed with one character for the accent it keeps as two" \
    "$(api 'Inventory/Items?mediaType=Series&search=renamed%20episod%C3%A9' | field "json.load(sys.stdin)['TotalCount']")" "1"
check "and so does a condition on the name" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&filters=$(filtered '[{"column":"name","op":"contains","value":"episod\u00e9"}]')" |
        field "json.load(sys.stdin)['TotalCount']")" "1"
check "an unsorted expansion keeps episode order whatever the episodes are called" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID&columnLevel=Series" |
        field "json.load(sys.stdin)['Rows'][-1]['Values']['name']")" "$RENAMED"
check "and asking for a sort still sorts them" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID&columnLevel=Series&sortBy=name" |
        field "json.load(sys.stdin)['Rows'][0]['Values']['name']")" "$RENAMED"
curl -sf -X POST "$BASE/Items/$EPISODE_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d @"$WORK/episode.json" >/dev/null || refused "Items/$EPISODE_ID"
i=0
until [ "$(printf '%s\n' "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID")" |
    field "json.load(sys.stdin)['Rows'][-1]['Values']['name'][-3:]")" = "E03" ] || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
check "and the name given back is the one the table shows again" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID" |
        field "','.join(r['Values']['name'][-3:] for r in json.load(sys.stdin)['Rows'])")" "E01,E02,E03"

check "the season level names the series, which its own name does not" \
    "$(api 'Inventory/Items?mediaType=Series&level=Season&sortBy=series' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['series']")" "Harbour Lights"
check "children keep the columns of the table they are shown in" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID&columnLevel=Series" |
        field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" \
    "$(api 'Inventory/Items?mediaType=Series&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")"

ALBUM=$(api 'Inventory/Items?mediaType=MusicAlbum')
check "album totals its tracks" \
    "$(printf '%s\n' "$ALBUM" | named 'Test Pattern' children)" "2"
check "album inherits the track codec" \
    "$(printf '%s\n' "$ALBUM" | named 'Test Pattern' audioCodec)" "flac"
check "album can be expanded" \
    "$(printf '%s\n' "$ALBUM" | field "[r['Expandable'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Test Pattern'][0]")" "True"
ALBUM_ID=$(printf '%s\n' "$ALBUM" | identify 'Test Pattern')
check "expanding an album yields its tracks" \
    "$(api "Inventory/Items?mediaType=MusicAlbum&level=Audio&parentIds=$ALBUM_ID" | field "json.load(sys.stdin)['TotalCount']")" "2"
check "a track filed loose beside the albums is listed with them, since no row opens to reach it" \
    "$(printf '%s\n' "$ALBUM" | field "(lambda d: '%s/%s' % (d['TotalCount'], [r['Expandable'] for r in d['Rows'] if r['Values']['name']=='Loose Single']))(json.load(sys.stdin))")" "2/[False]"
check "and the totals weigh it along with the albums" \
    "$(printf '%s\n' "$ALBUM" | field "json.load(sys.stdin)['TotalSize']")" \
    "$(find "$WORK/media/music" -name '*.flac' -exec cat {} + | wc -c)"
check "and so does the export" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=MusicAlbum&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
print(','.join(sorted(r[0] for r in rows[1:])))")" "Loose Single,Test Pattern"
curl -sf -X POST "$BASE/Inventory/Columns?level=Photo" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","size","container","resolution","height"]' >/dev/null || refused "Inventory/Columns?level=Photo"
PHOTOS=$(api 'Inventory/Items?mediaType=Photo&sortBy=size&descending=true')
check "a photo reports the dimensions jellyfin read off the file" \
    "$(printf '%s\n' "$PHOTOS" | field "json.load(sys.stdin)['Rows'][0]['Values']['resolution']")" "4032x3024"
check "and the size that goes with them" \
    "$(printf '%s\n' "$PHOTOS" | field "json.load(sys.stdin)['Rows'][0]['Values']['height']")" "3024"
check "a file jellyfin records no container for is named after one" \
    "$(printf '%s\n' "$PHOTOS" | field "json.load(sys.stdin)['Rows'][0]['Values']['container']")" "jpg"
check "which holds for a book too" \
    "$(api 'Inventory/Items?mediaType=Book' | field "json.load(sys.stdin)['Rows'][0]['Values']['container']")" "epub"
check "a row names the library it was found in" \
    "$(api 'Inventory/Items?mediaType=Book' | field "json.load(sys.stdin)['Rows'][0]['Values']['library']")" "Books"
check "and one of the same kind in another library names that one" \
    "$(api 'Inventory/Items?mediaType=Book' | named 'The Second Shelf' library)" "Shelf"
check "nor does a book run for the second jellyfin measures its reading progress in" \
    "$(api 'Inventory/Items?mediaType=Book' | field "json.load(sys.stdin)['TotalDuration']")" "0"
check "a book is not given a size per hour" \
    "$(api 'Inventory/Items?mediaType=Book' | field "'sizePerHour' in [c['Key'] for c in json.load(sys.stdin)['Columns']]")" "False"
curl -sf -X POST "$BASE/Inventory/Columns?level=Book" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","container","videoCodec","audioTracks"]' >/dev/null || refused "Inventory/Columns?level=Book"
check "a book carries none of the columns that are read off a stream" \
    "$(api 'Inventory/Items?mediaType=Book' |
        field "(lambda v: v['videoCodec'] is None and v['audioTracks'] is None)(json.load(sys.stdin)['Rows'][0]['Values'])")" "True"

check "the totals count a match once, not once per level it was found on" \
    "$(api 'Inventory/Items?mediaType=Series&search=Long%20Run' |
        field "json.load(sys.stdin)['TotalSize']")" \
    "$(api 'Inventory/Items?mediaType=Series' | named 'Long Run' size)"
check "search reaches a row through its path when its name carries nothing" \
    "$(api 'Inventory/Items?mediaType=Series&search=2020' | field "json.load(sys.stdin)['TotalCount']")" "5"
check "and reports every matching row it found" \
    "$(api 'Inventory/Items?mediaType=Series&search=Long%20Run' | field "json.load(sys.stdin)['TotalCount']")" "5"
check "a season a search finds below its show names the show, while an episode named after it and a plain listing do not" \
    "$(api 'Inventory/Items?mediaType=Series&search=Long%20Run&limit=1000' |
        field "','.join(sorted('%s=%s' % (r['Values']['name'], r.get('Within')) for r in json.load(sys.stdin)['Rows']))")/$(api \
            'Inventory/Items?mediaType=Series&level=Season&limit=1000' | field "any('Within' in r for r in json.load(sys.stdin)['Rows'])")" \
    "Long Run S01E01=None,Long Run S02E01=None,Long Run=None,Season 1=Long Run,Season 2=Long Run/False"
check "and a track names its album, and a file its book" \
    "$(api 'Inventory/Items?mediaType=MusicAlbum&search=Track&limit=1000' |
        field "','.join(sorted('%s=%s' % (r['Values']['name'], r.get('Within')) for r in json.load(sys.stdin)['Rows']))")/$(api \
            'Inventory/Items?mediaType=AudioBook&level=Folder&search=Part&limit=1000' |
            field "','.join(sorted('%s=%s' % (r['Values']['name'], r.get('Within')) for r in json.load(sys.stdin)['Rows']))")" \
    "Track 1=Test Pattern,Track 2=Test Pattern/Disc 1 Part 1=The Disc Book,Disc 1 Part 2=The Disc Book,Disc 2 Part 1=The Disc Book,Part 1=The Long Book,Part 2=The Long Book,Part 3=The Long Book"
check "an export adds up to the total the table shows, rather than to the levels put together" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&format=csv&search=Long%20Run" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
size = rows[0].index('Size (B)')
print(sum(int(r[size] or 0) for r in rows[1:]))")" \
    "$(api 'Inventory/Items?mediaType=Series&search=Long%20Run' | field "json.load(sys.stdin)['TotalSize']")"
check "a number the children disagree on is worded, not left looking unrecorded" \
    "$(api 'Inventory/Items?mediaType=Series&culture=de' | named 'Long Run' height)" "Gemischt"
check "and one they agree on is the value itself" \
    "$(api 'Inventory/Items?mediaType=Series' | named 'Harbour Lights' height)" "1080"
PATCHY=$(api 'Inventory/Items?mediaType=Series&culture=de')
check "a folder whose items are not all measured reports no rate rather than a wrong one" \
    "$(printf '%s\n' "$PATCHY" | named 'Patchy' totalBitrate)" "None"
check "and no size per hour either" \
    "$(printf '%s\n' "$PATCHY" | named 'Patchy' sizePerHour)" "None"
check "a file that was never probed reports no track count rather than none at all" \
    "$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=Series' |
        named 'Patchy S01E06' audioTracks)" "None"
check "a codec only some of the items below carry is not read as all of them" \
    "$(printf '%s\n' "$PATCHY" | named 'Patchy' videoCodec)" "Gemischt"
check "while a rate over items that are all measured is still given" \
    "$(api 'Inventory/Items?mediaType=Series' |
        field "[r['Values']['totalBitrate'] is not None for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Harbour Lights'][0]")" "True"
check "resolution sorts by how many pixels it is, not by how the text reads" \
    "$(api 'Inventory/Items?mediaType=Photo&sortBy=resolution' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['resolution']")" "800x600"
QUALITY=$(api 'Inventory/Items?mediaType=Movie&columnLevel=MusicVideo&sortBy=quality')
check "a frame is named by its class, the way jellyfin names it" \
    "$(printf '%s\n' "$QUALITY" | named 'Blue Harbour (2021)' quality)/$(printf '%s\n' "$QUALITY" | named 'Night Signal (2023)' quality)" "1080p/4K"
check "a film cropped to scope is still the class its width puts it in" \
    "$(printf '%s\n' "$QUALITY" | field "[r['Values']['quality'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name'].startswith(chr(196))][0]")" "1080p"
check "and one filmed upright is classed by its long side" \
    "$(printf '%s\n' "$QUALITY" | named '=Formula Trap (2024)' quality)" "240p"
check "quality sorts by class, not by how the text reads, and one made of several right after its lowest" \
    "$(printf '%s\n' "$QUALITY" | field "','.join(dict.fromkeys(r['Values']['quality'] for r in json.load(sys.stdin)['Rows']))")" "240p,360p,360p+,1080p,4K"
curl -sf -X POST "$BASE/Inventory/Columns?level=MusicVideo" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","series","genres"]' >/dev/null || refused "Inventory/Columns?level=MusicVideo"
GENRES=$(api 'Inventory/Items?mediaType=Movie&columnLevel=MusicVideo')
check "a film lists its genres in the order its metadata names them" \
    "$(printf '%s\n' "$GENRES" | named 'Blue Harbour (2021)' genres)" "Mystery, Drama"
check "and one without any is empty" \
    "$(printf '%s\n' "$GENRES" | named 'Night Signal (2023)' genres)" "None"
EPISODES=$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=MusicVideo')
check "a series carries its own genres, and so do its season and an episode that has none" \
    "$(api 'Inventory/Items?mediaType=Series&columnLevel=MusicVideo' | named 'Harbour Lights' genres)/$(api 'Inventory/Items?mediaType=Series&level=Season&columnLevel=MusicVideo' |
        field "[r['Values']['genres'] for r in json.load(sys.stdin)['Rows'] if r['Values']['series']=='Harbour Lights'][0]")/$(printf '%s\n' "$EPISODES" | named 'Harbour Lights S01E01' genres)" \
    "Documentary/Documentary/Documentary"
check "while an episode that names its own keeps them" \
    "$(printf '%s\n' "$EPISODES" | named 'Harbour Lights S01E03' genres)" "Comedy"
check "and one whose series has none is empty" \
    "$(printf '%s\n' "$EPISODES" | named 'Long Run S01E01' genres)" "None"
check "an album has every genre of its tracks rather than reading as mixed" \
    "$(api 'Inventory/Items?mediaType=MusicAlbum&columnLevel=MusicVideo' | named 'Test Pattern' genres)" "Ambient, Electronic"
check "umlauts sort where the language puts them, not where their code point does" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=name' |
        field "(lambda n: n.index([x for x in n if x.startswith(chr(196))][0]) < n.index('Blue Harbour (2021)'))([r['Values']['name'] for r in json.load(sys.stdin)['Rows']])")" "True"

check "search narrows the rows" \
    "$(api 'Inventory/Items?mediaType=Series&level=Episode&search=S01E02' | field "json.load(sys.stdin)['TotalCount']")" "1"
check "search from the series view reaches the episodes below it" \
    "$(api 'Inventory/Items?mediaType=Series&search=S01E02' | field "json.load(sys.stdin)['TotalCount']")" "1"
# The conditions travel as JSON, which a query string has to have escaped.
names() { field "','.join(sorted(r['Values']['name'] for r in json.load(sys.stdin)['Rows']))"; }

HEVC=$(filtered '[{"column":"videoCodec","op":"eq","value":"hevc"}]')
check "a search or a filter value holding a noncharacter is answered rather than refused" \
    "$(api 'Inventory/Items?mediaType=Movie&search=%EF%BF%BE' | field "json.load(sys.stdin)['TotalCount']")/$(api \
        "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"name","op":"contains","value":"\uFFFE"}]')" | field "json.load(sys.stdin)['TotalCount']")" "0/0"
check "a filter keeps the rows that meet it" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$HEVC" | names)" "Night Signal (2023)"
check "and the totals are those of what is left" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$HEVC" | field "json.load(sys.stdin)['TotalSize']")" \
    "$(wc -c <"$WORK/media/movies/Night Signal (2023)/Night Signal (2023).mkv" | tr -d ' ')"
check "a number is held against the value it was given" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"height","op":"ge","value":1080}]')" | names)" \
    "Blue Harbour (2021),Night Signal (2023)"
check "a size, a runtime and a rate are held against bytes, seconds and bits per second" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered "[{\"column\":\"size\",\"op\":\"ge\",\"value\":$FEATURE}]")" | names)/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"duration","op":"le","value":3}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"sizePerHour","op":"ge","value":2000000000}]')" | names)/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"audioBitrate","op":"ge","value":600000}]')" | names)" \
    "Blue Harbour (2021)/2/Blue Harbour (2021),Night Signal (2023)/Night Signal (2023)"
check "a class finds the film its height alone would miss" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"eq","value":"1080p"}]')" |
        field "json.load(sys.stdin)['TotalCount']")" "2"
check "and a class is held against another by its place among them, not by how it reads" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"ge","value":"1080p"}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"le","value":"360p"}]')" |
            field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"eq","value":"4k"}]')" | names)" \
    "3/2/Night Signal (2023)"
check "a quality made of several classes meets at least the classes its lowest reaches, and no other condition" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"ge","value":"360p"}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"le","value":"4K"}]')" |
            field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"eq","value":"360p"}]')" |
            names)/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"quality","op":"ne","value":"1080p"}]')" | field "json.load(sys.stdin)['TotalCount']")" \
    "6/5/Two Part Feature (2019)/3"
check "text is held against the value whatever its case" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"videoCodec","op":"eq","value":"HEVC"}]')" | names)" "Night Signal (2023)"
check "a genre is found among the others a film has" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"genres","op":"contains","value":"drama"}]')" | names)" "Blue Harbour (2021)"
check "= and ≠ hold a value against each one a list carries" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"genres","op":"eq","value":"drama"}]')" | names)/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"genres","op":"ne","value":"drama"}]')" | field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Series&level=Episode&filters=$(filtered '[{"column":"audioLanguages","op":"eq","value":"eng"}]')" | field "json.load(sys.stdin)['TotalCount']")" \
    "Blue Harbour (2021)/6/3"
check "and the schema says which columns are such lists" \
    "$(printf '%s\n' "$SCHEMA" | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'] if c['List'])")" \
    "genres,collections,playlists,artists,authors,narrators,audioLanguages,subtitleLanguages"
check "and an episode by the genre of its series" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&filters=$(filtered '[{"column":"genres","op":"eq","value":"documentary"}]')" | names)" \
    "Harbour Lights S01E01,Harbour Lights S01E02"

check "a script that names no level gets the files of the audiobook tab, as before books were a level" \
    "$(api 'Inventory/Items?mediaType=AudioBook' | field "json.load(sys.stdin)['TotalCount']")" "9"
GUID=$(field "json.load(open('$WORK/config/plugins/Inventory/meta.json'))['guid']" </dev/null)
# Stores the audiobook presets as given, through jellyfin's own endpoint the way an older version left them.
presets() {
    curl -sf -X POST "$BASE/Plugins/$GUID/Configuration" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
        -d "$(api "Plugins/$GUID/Configuration" | field "json.dumps((lambda c: c | {'Presets': [p for p in c['Presets'] if p['Level'] not in ('Folder', 'AudioBook')] + $1})(json.load(sys.stdin)))")" \
        >/dev/null || refused "Plugins/$GUID/Configuration"
}
shown() { api "Inventory/Items?mediaType=AudioBook&level=$1&limit=1" | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])"; }
presets '[{"Level": "AudioBook", "Columns": ["name", "size"]}]'
check "columns chosen for the audiobook tab before it had books show on its books" "$(shown Folder)" "name,size"
curl -sf -X POST "$BASE/Inventory/Columns?level=AudioBook" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","duration"]' >/dev/null || refused "Inventory/Columns?level=AudioBook"
check "and stay there once its files are given others" "$(shown Folder)/$(shown AudioBook)" "name,size/name,duration"
presets '[]'
curl -sf -X POST "$BASE/Inventory/Columns?level=AudioBook" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","duration"]' >/dev/null || refused "Inventory/Columns?level=AudioBook"
check "while books that had none keep their defaults when only the files are given columns" \
    "$(shown Folder)" "name,authors,narrators,year,children,size,duration,sizePerHour,container"
curl -sf -X POST "$BASE/Inventory/Columns?level=Folder" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","year","genres","artists","authors","narrators","children","size","duration","container","dateAdded","played"]' >/dev/null || refused "Inventory/Columns?level=Folder"
BOOKS=$(api 'Inventory/Items?mediaType=AudioBook&level=Folder')
check "an audiobook in several files is one row, and one alone in its folder or filed loose is its file" \
    "$(printf '%s\n' "$BOOKS" | field "','.join(sorted(r['Values']['name'] for r in json.load(sys.stdin)['Rows']))")" \
    "A Second Story,A Short Story,Loose Tale,The Disc Book,The Long Book"
check "names sort the way jellyfin sorts them, without the article in front" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder&sortBy=name' | field "','.join(r['Values']['name'] for r in json.load(sys.stdin)['Rows'])")" \
    "The Disc Book,The Long Book,Loose Tale,A Second Story,A Short Story"
check "and one alone in its folder does not open, though its author's folder holds another" \
    "$(printf '%s\n' "$BOOKS" | field "sorted((r['Values']['name'], r['Expandable'], r['Values']['children']) for r in json.load(sys.stdin)['Rows'] if r['Values']['name'] in ('A Short Story', 'A Second Story'))")" \
    "[('A Second Story', False, None), ('A Short Story', False, None)]"
DISC_BOOK=$(printf '%s\n' "$BOOKS" | identify 'The Disc Book')
check "a book on two discs is one book, its files in the order they play" \
    "$(api "Inventory/Items?mediaType=AudioBook&level=AudioBook&parentIds=$DISC_BOOK&columnLevel=Folder" | field "','.join(r['Values']['name'] for r in json.load(sys.stdin)['Rows'])")" \
    "Disc 1 Part 1,Disc 1 Part 2,Disc 2 Part 1"
check "a book is named after the album its files carry rather than its folder, and opens to them" \
    "$(printf '%s\n' "$BOOKS" | field "[(r['Expandable'], r['Values']['children']) for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='The Long Book'][0]")" \
    "(True, 3)"
check "and takes its year, its genres and its people from them" \
    "$(printf '%s\n' "$BOOKS" | field "(lambda v: '|'.join(str(v[k]) for k in ('year', 'genres', 'authors', 'narrators', 'artists')))([r['Values'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='The Long Book'][0])")" \
    "2020|Mystery|Ada Author|Nick Narrator|None"
check "it weighs and runs what its files do" \
    "$(printf '%s\n' "$BOOKS" | field "(lambda v: '%s/%s' % (v['size'], round(v['duration'])))([r['Values'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='The Long Book'][0])")" \
    "$(cat "$WORK/media/audiobooks/Ada Author/Long Book (2020)"/*.mp3 | wc -c | tr -d ' ')/18"
LONG_BOOK=$(printf '%s\n' "$BOOKS" | identify 'The Long Book')
BOOK_FILES=$(api "Inventory/Items?mediaType=AudioBook&level=AudioBook&parentIds=$LONG_BOOK&columnLevel=Folder")
check "it was added when its first file was, not when a scan found its folder" \
    "$(printf '%s\n' "$BOOKS" | named 'The Long Book' dateAdded)" \
    "$(api "Inventory/Items?mediaType=AudioBook&level=AudioBook&parentIds=$LONG_BOOK&columnLevel=Video" | field "min(r['Values']['dateAdded'] for r in json.load(sys.stdin)['Rows'])")"
check "and lists them in the order they play" \
    "$(printf '%s\n' "$BOOK_FILES" | field "','.join(r['Values']['name'] for r in json.load(sys.stdin)['Rows'])")" "Part 1,Part 2,Part 3"
check "a file of an audiobook leaves its artists to the authors column" \
    "$(printf '%s\n' "$BOOK_FILES" | named 'Part 1' artists)/$(printf '%s\n' "$BOOK_FILES" | named 'Part 1' authors)" "None/Ada Author"
check "a search from the top finds a book and its files, and counts their bytes once" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder&search=Long%20Book' | field "(lambda d: '%s/%s' % (d['TotalCount'], d['TotalSize']))(json.load(sys.stdin))")" \
    "4/$(cat "$WORK/media/audiobooks/Ada Author/Long Book (2020)"/*.mp3 | wc -c | tr -d ' ')"
play "$(printf '%s\n' "$BOOK_FILES" | identify 'Part 1')"
play "$(printf '%s\n' "$BOOK_FILES" | identify 'Part 2')"
check "a book is not played while a file of it is left" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder' | named 'The Long Book' played)" "False"
play "$(printf '%s\n' "$BOOK_FILES" | identify 'Part 3')"
check "and is once every file is" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder' | named 'The Long Book' played)" "True"
check "an audiobook kept as an m4b names that as its container" \
    "$(printf '%s\n' "$BOOKS" | field "[r['Values'].get('container') for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='A Short Story'][0]")" "m4b"
check "a search finds a book and its files by who reads them" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder&search=nick' | names)" "Part 1,Part 2,Part 3,The Long Book"
check "and an album by its album artist" \
    "$(api 'Inventory/Items?mediaType=MusicAlbum&search=ensemble' | names)" "Test Pattern"
check "a book is found by its author" \
    "$(api "Inventory/Items?mediaType=AudioBook&level=Folder&filters=$(filtered '[{"column":"authors","op":"contains","value":"ada"}]')" | names)" \
    "A Second Story,A Short Story,The Disc Book,The Long Book"
check "an ebook names the author jellyfin read from it" \
    "$(api 'Inventory/Items?mediaType=Book&columnLevel=Folder' | named 'The Fixture Manual' authors)" "A. Tester"
check "a track names its artists, and an album its album artists" \
    "$(api 'Inventory/Items?mediaType=MusicAlbum&level=Audio&columnLevel=Folder' | named 'Track 1' artists)/$(api 'Inventory/Items?mediaType=MusicAlbum&columnLevel=Folder' | named 'Test Pattern' artists)" \
    "The Fixtures/Fixture Ensemble"
curl -sf -X POST "$BASE/Inventory/Expand?mediaType=AudioBook&level=AudioBook" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/Expand?mediaType=AudioBook"
check "the audiobook tab keeps how far it opens under its own name" \
    "$(api 'Inventory/Schema' | field "[t['ExpandedTo'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='AudioBook'][0]")" "AudioBook"
curl -sf -X POST "$BASE/Inventory/Expand?mediaType=AudioBook&level=Folder" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/Expand?mediaType=AudioBook"
# Saves an item the way a client does, sending it back whole with the given fields changed.
edit() {
    python3 - "$BASE" "$TOKEN" "$USER_ID" "$1" "$2" <<'EDIT'
import json, sys, urllib.request
base, token, user, item, changes = sys.argv[1:]
def call(path, body=None):
    request = urllib.request.Request(base + path, None if body is None else json.dumps(body).encode(), method='GET' if body is None else 'POST',
                                     headers={'Authorization': 'MediaBrowser Token="%s"' % token, 'Content-Type': 'application/json'})
    return urllib.request.urlopen(request).read()
call('/Items/' + item, json.loads(call('/Items/%s?userId=%s' % (item, user))) | json.loads(changes))
EDIT
}
# Saved the way the audiobooks plugin saves an edit, since jellyfin's own editor locks nothing.
edit "$LONG_BOOK" '{"Name": "The Edited Book", "Genres": ["Satire"], "LockedFields": ["Name", "Genres"]}'
check "a book edited and locked in jellyfin shows the title and genres it was given" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder' | named 'The Edited Book' genres)" "Satire"
edit "$LONG_BOOK" '{"Name": "Long Book (2020)"}'
check "and one locked under the name of its folder keeps that name rather than its album's" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder' | named 'Long Book (2020)' genres)" "Satire"
# Saved the way jellyfin's own editor saves it, which locks nothing.
edit "$DISC_BOOK" '{"Name": "The Renamed Book", "Genres": ["Fable"], "LockedFields": []}'
check "and one edited without a lock does too, since its folder no longer goes by its name on disk" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder' | named 'The Renamed Book' genres)" "Fable"
edit "$DISC_BOOK" '{"Genres": [], "LockedFields": ["Genres"]}'
check "while genres emptied and locked stay empty rather than falling back on its files" \
    "$(api 'Inventory/Items?mediaType=AudioBook&level=Folder' | named 'The Renamed Book' genres)" "None"
HARBOUR=$(api 'Inventory/Items?mediaType=Movie' | identify 'Blue Harbour (2021)')
edit "$HARBOUR" '{"ForcedSortName": "Zzz"}'
check "a sort title set in jellyfin takes the place of the name" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=name&descending=true&limit=1' | field "json.load(sys.stdin)['Rows'][0]['Values']['name']")" "Blue Harbour (2021)"
edit "$HARBOUR" '{"ForcedSortName": ""}'
DOUBLE_CUT=$(api 'Inventory/Items?mediaType=Movie' | identify 'Double Cut (2022)')
edit "$DOUBLE_CUT" '{"ForcedSortName": "Aaa"}'
check "and the files of a film kept in several versions sort by its sort title too" \
    "$(api 'Inventory/Items?mediaType=Movie&level=Version&sortBy=name&limit=1000' | field "','.join([r['Values']['name'][:17] for r in json.load(sys.stdin)['Rows'] if r['Values']['name'][0].isalpha()][:2])")" \
    "Double Cut (2022),Double Cut (2022)"
edit "$DOUBLE_CUT" '{"ForcedSortName": ""}'
SORTED_SHOW=$(api 'Inventory/Items?mediaType=Series' | identify 'Harbour Lights')
SORTED_SEASON=$(api 'Inventory/Items?mediaType=Series&level=Season&columnLevel=Series&limit=1000' | identify 'Season 2')
edit "$SORTED_SHOW" '{"ForcedSortName": "Zzz"}'
edit "$SORTED_SEASON" '{"ForcedSortName": "Aaa"}'
edit "$LONG_BOOK" '{"ForcedSortName": "Zzz"}'
first() { api "Inventory/Items?mediaType=$1&sortBy=name&limit=1$2" | field "json.load(sys.stdin)['Rows'][0]['Values']['name']"; }
check "a sort title set on a series, a season or a book sorts it too" \
    "$(first Series '&descending=true')/$(first Series '&level=Season')/$(first AudioBook '&level=Folder&descending=true')" \
    "Harbour Lights/Season 2/Long Book (2020)"
for sorted in "$SORTED_SHOW" "$SORTED_SEASON" "$LONG_BOOK"; do
    edit "$sorted" '{"ForcedSortName": ""}'
done
edit "$HARBOUR" '{"Name": "_Blue Harbour (2021)"}'
edit "$(api 'Inventory/Items?mediaType=Movie' | identify 'Night Signal (2023)')" '{"Name": "#Night Signal (2023)"}'
check "names that open with a sign sort in the byte order jellyfin keeps them in" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=name&limit=1000' | field "','.join(r['Values']['name'][:2] for r in json.load(sys.stdin)['Rows'] if r['Values']['name'][0] in '#=_')")" \
    "#N,=F,_B"
edit "$HARBOUR" '{"Name": "Blue Harbour (2021)"}'
edit "$(api 'Inventory/Items?mediaType=Movie' | identify '#Night Signal (2023)')" '{"Name": "Night Signal (2023)"}'
COMMA=$(api 'Inventory/Items?mediaType=Movie' | identify 'Night Signal (2023)')
edit "$COMMA" '{"Genres": ["Crime, Thriller"], "LockedFields": ["Genres"]}'
check "a name with a comma in it is one value of a list to = and ≠" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"genres","op":"eq","value":"crime, thriller"}]')" | names)|$(api \
        "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"genres","op":"eq","value":"crime"}]')" | names)|$(api \
            "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"genres","op":"ne","value":"Crime, Thriller"}]')" | field "json.load(sys.stdin)['TotalCount']")|$(api \
            'Inventory/Items?mediaType=Movie&columnLevel=MusicVideo' | named 'Night Signal (2023)' genres)" \
    "Night Signal (2023)||6|Crime, Thriller"
edit "$COMMA" '{"Genres": [], "LockedFields": []}'
curl -sf -X POST "$BASE/Inventory/Columns?level=MusicVideo" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","duplicates"]' >/dev/null || refused "Inventory/Columns?level=MusicVideo"
twins() { api "Inventory/Items?mediaType=$1&columnLevel=MusicVideo&limit=1000${2:-}" | field "','.join('%s=%s' % (r['Values']['name'], r['Values']['duplicates']) for r in sorted(json.load(sys.stdin)['Rows'], key=lambda r: r['Values']['name']))"; }
check "no film counts a duplicate while no provider has identified any" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=MusicVideo' | field "sorted({str(r['Values']['duplicates']) for r in json.load(sys.stdin)['Rows']})")" "['None']"
edit "$(api 'Inventory/Items?mediaType=Movie' | identify 'Blue Harbour (2021)')" '{"ProviderIds": {"Tmdb": "1001"}}'
edit "$(api 'Inventory/Items?mediaType=Movie' | identify 'Two Part Feature (2019)')" '{"ProviderIds": {"Tmdb": "1001", "Imdb": "tt0000002"}}'
edit "$(api 'Inventory/Items?mediaType=Movie' | identify '=Formula Trap (2024)')" '{"ProviderIds": {"Imdb": "TT0000002"}}'
edit "$COMMA" '{"ProviderIds": {"Tmdb": "1002", "Tvdb": "1001"}}'
i=0
until [ "$(twins Movie | grep -c '=2' || true)" = 3 ] || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
check "a film is the same title as one a provider gave the same id, and as a third that shares another id with that one" \
    "$(twins Movie)" \
    "=Formula Trap (2024)=2,Blue Harbour (2021)=2,Double Cut (2022)=None,Night Signal (2023)=0,Two Cuts (2019)=None,Two Part Feature (2019)=2,Ärger, \"Quoted\" & <Mövie> (2018)=None"
check "and a filter finds the films kept twice" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"duplicates","op":"ge","value":1}]')" | names)" \
    "=Formula Trap (2024),Blue Harbour (2021),Two Part Feature (2019)"
TRACKS=$(api 'Inventory/Items?mediaType=MusicAlbum&level=Audio' | field "' '.join(r['Id'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name'] in ('Track 1', 'Track 2'))")
tagged() {
    n=0
    for track in $TRACKS; do
        n=$((n + 1))
        edit "$track" "{\"ProviderIds\": {\"MusicBrainzTrack\": \"5e8c2f6a-0000-4000-8000-00000000000$([ "$1" = same ] && echo 1 || echo $n)\", \"MusicBrainzAlbum\": \"5e8c2f6a-0000-4000-8000-000000000009\"}}"
    done
    i=0
    until twins MusicAlbum '&level=Audio' | grep -q "Track 2=$2" || [ "$i" -gt 15 ]; do
        i=$((i + 1))
        sleep 1
    done
    twins MusicAlbum '&level=Audio'
}
check "the tracks of one album are not one title by the album id they share" "$(tagged apart 0)" "Loose Single=None,Track 1=0,Track 2=0"
check "while two that MusicBrainz gave one track id count each other" "$(tagged same 1)" "Loose Single=None,Track 1=1,Track 2=1"
for film in "Blue Harbour (2021)" "Two Part Feature (2019)" "=Formula Trap (2024)" "Night Signal (2023)"; do
    edit "$(api 'Inventory/Items?mediaType=Movie' | identify "$film")" '{"ProviderIds": {}}'
done
for track in $TRACKS; do
    edit "$track" '{"ProviderIds": {}}'
done
check "a rate is held against the digits the table shows, not the ones it is kept as" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"frameRate","op":"eq","value":23.976}]')" | names)|$(api \
        "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"frameRate","op":"eq","value":23.98}]')" | names)" "Blue Harbour (2021)|"
check "a truth value that is false is a value, not an empty cell" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"interlaced","op":"eq","value":false}]')" |
        field "json.load(sys.stdin)['TotalCount']")" "7"
check "several conditions all have to be met" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"height","op":"ge","value":"1080"},{"column":"audioCodec","op":"contains","value":"AAC"}]')" | names)" \
    "Blue Harbour (2021)"
check "an empty cell meets a negated condition, since it does not hold the value either" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"audioCodec","op":"notContains","value":"aac"}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"audioCodec","op":"ne","value":"aac"}]')" |
            field "json.load(sys.stdin)['TotalCount']")" "3/3"
check "a bound belongs to the range it closes" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"height","op":"le","value":1080}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"height","op":"le","value":1079}]')" |
            field "json.load(sys.stdin)['TotalCount']")" "4/3"
check "a number only some of the items below carry is not read as all of them" \
    "$(api "Inventory/Items?mediaType=Series&filters=$(filtered '[{"column":"height","op":"ge","value":0}]')" | names)" "Harbour Lights"
check "an episode is found by its season and by its number" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&columnLevel=Series&filters=$(filtered '[{"column":"season","op":"eq","value":2}]')" | names)/$(api "Inventory/Items?mediaType=Series&level=Episode&columnLevel=Series&filters=$(filtered '[{"column":"episode","op":"eq","value":5}]')" | names)" \
    "Long Run S02E01/Patchy S01E05"
check "a film is found by its year" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"year","op":"eq","value":2021}]')" | names)" "Blue Harbour (2021)"
check "a track that names no language is found as undetermined" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"audioLanguages","op":"eq","value":"und"}]')" |
        field "json.load(sys.stdin)['TotalCount']")" "5"
check "search ignores case" \
    "$(api 'Inventory/Items?mediaType=Series&search=long%20run' | field "json.load(sys.stdin)['TotalCount']")" "5"
check "a cell can be asked whether it holds anything at all" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"audioCodec","op":"empty"}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"audioCodec","op":"notEmpty"}]')" |
            field "json.load(sys.stdin)['TotalCount']")" "2/5"
check "a date is held against the day" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"dateAdded","op":"ge","value":"2000-01-01"}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"dateAdded","op":"le","value":"2000-01-01"}]')" |
            field "json.load(sys.stdin)['TotalCount']")" "7/0"
ADDED=$(printf '%s\n' "$STREAMS" | field "[r['Values']['dateAdded'][:10] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Night Signal (2023)'][0]")
check "and a day is met by every hour of it" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered "[{\"column\":\"dateAdded\",\"op\":\"eq\",\"value\":\"$ADDED\"}]")" |
        field "'Night Signal (2023)' in [r['Values']['name'] for r in json.load(sys.stdin)['Rows']]")" "True"
check "a folder whose children disagree meets no condition on that column, not even a negated one" \
    "$(api "Inventory/Items?mediaType=Series&filters=$(filtered '[{"column":"videoCodec","op":"ne","value":"hevc"}]')" | names)" \
    "Harbour Lights"
check "nor does it read as empty, or as holding something" \
    "$(api "Inventory/Items?mediaType=Series&filters=$(filtered '[{"column":"videoCodec","op":"empty"}]')" |
        field "json.load(sys.stdin)['TotalCount']")/$(api "Inventory/Items?mediaType=Series&filters=$(filtered '[{"column":"videoCodec","op":"notEmpty"}]')" | names)" \
    "0/Harbour Lights"
check "while the level below it is filtered file by file" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&columnLevel=Series&filters=$HEVC" | names)" "Long Run S02E01"
check "a search across the levels is filtered on each of them, and still weighs a file once" \
    "$(api "Inventory/Items?mediaType=Series&search=Long%20Run&filters=$HEVC" |
        field "(lambda d: '%s/%s' % (d['TotalCount'], d['TotalSize']))(json.load(sys.stdin))")" \
    "2/$(wc -c <"$WORK/media/shows/Long Run (2020)/Season 02/Long Run S02E01.mkv" | tr -d ' ')"
check "the children of a row are filtered as well" \
    "$(api "Inventory/Items?mediaType=Series&level=Season&parentIds=$(printf '%s\n' "$SERIES" | identify 'Long Run')&filters=$HEVC" |
        field "json.load(sys.stdin)['TotalCount']")" "1"
check "an export is filtered the way the table is" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=csv&filters=$HEVC" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
print(','.join(r[0] for r in rows[1:]))")" "Night Signal (2023)"
for bad in '[{"column":"siez","op":"ge","value":"1"}]' '[{"column":"height","op":"contains","value":"1"}]' \
    '[{"column":"height","op":"ge","value":"tall"}]' '[{"column":"name","op":"contains"}]' '{"column":"name"}' 'not json' \
    '[{"column":"name","op":"ge","value":"a"}]' '[{"column":"interlaced","op":"ne","value":true}]' \
    '[{"column":"size","op":"ge","value":"Infinity"}]' '[null]' '[{"column":"size","op":"eq","value":1}]' \
    '[{"column":"name","op":"contains","value":"\ud800"}]' '[{"column":"quality","op":"ge","value":"1090p"}]' \
    '[{"column":"quality","op":"contains","value":"1080"}]'; do
    check "a filter that cannot be read is refused: $bad" \
        "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Movie&filters=$(filtered "$bad")" \
            -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
done
check "more conditions than a request may carry are refused, not cut short" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Movie&filters=$(filtered "$(python3 -c "
import json
print(json.dumps([{'column': 'name', 'op': 'contains', 'value': 'a'}] * 21))")")" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "while exactly as many are taken" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Movie&filters=$(filtered "$(python3 -c "
import json
print(json.dumps([{'column': 'name', 'op': 'contains', 'value': 'a'}] * 20))")")" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "200"
check "and the schema says how many that is" \
    "$(printf '%s\n' "$SCHEMA" | field "json.load(sys.stdin)['MaxFilters']")" "20"
check "an export refuses a filter it cannot read, rather than writing every row" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Export?mediaType=Movie&format=csv&filters=$(filtered '[{"column":"siez","op":"ge","value":"1"}]')" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "the schema says which conditions a column can be held against" \
    "$(printf '%s\n' "$SCHEMA" | field "' '.join('%s=%s' % (c['Key'], ','.join(c['Operators'])) for c in json.load(sys.stdin)['Columns'] if c['Key'] in ('name', 'size', 'quality', 'height', 'played'))")" \
    "name=contains,notContains,eq,ne,empty,notEmpty size=ge,le,empty,notEmpty quality=ge,le,eq,ne,empty,notEmpty height=ge,le,eq,ne,empty,notEmpty played=eq,empty,notEmpty"
check "and the classes a quality can be held against, in their order" \
    "$(printf '%s\n' "$SCHEMA" | field "' '.join('%s=%s' % (c['Key'], ','.join(c['Values'])) for c in json.load(sys.stdin)['Columns'] if c.get('Values'))")" \
    "quality=144p,240p,360p,384p,404p,480p,540p,576p,720p,1080p,1440p,4K,8K"

check "album totals the channel count of its tracks" \
    "$(api 'Inventory/Items?mediaType=MusicAlbum' | named 'Test Pattern' audioChannels)" "1"

curl -sf -X POST "$BASE/Inventory/Columns?level=Episode" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","audioLanguages","no-such-column"]' >/dev/null || refused "Inventory/Columns?level=Episode"
PICKED=$(api 'Inventory/Items?mediaType=Series&level=Episode&limit=1')
check "stored columns are honored, in the order they were given" \
    "$(printf '%s\n' "$PICKED" | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" "name,audioLanguages"

curl -sf -X POST "$BASE/Inventory/Columns?level=Episode" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["audioLanguages","name"]' >/dev/null || refused "Inventory/Columns?level=Episode"
check "a reordered selection keeps its order" \
    "$(api 'Inventory/Items?mediaType=Series&level=Episode&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" "audioLanguages,name"
check "both audio languages are listed, in a stable order" \
    "$(printf '%s\n' "$PICKED" | field "json.load(sys.stdin)['Rows'][0]['Values']['audioLanguages']")" "deu, eng"

SERIES_IDS=$(api 'Inventory/Items?mediaType=Series' | field "','.join(r['Id'] for r in json.load(sys.stdin)['Rows'])")
BOTH=$(api "Inventory/Items?mediaType=Series&level=Season&parentIds=$SERIES_IDS")
check "several parents in one call return every season between them" \
    "$(printf '%s\n' "$BOTH" | field "json.load(sys.stdin)['TotalCount']")" "4"
check "each returned child names the parent it belongs to" \
    "$(printf '%s\n' "$BOTH" | field "len({r['ParentId'] for r in json.load(sys.stdin)['Rows']})")" "3"
check "a parentIds list that holds nothing usable is rejected" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Series&level=Season&parentIds=not-an-id" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "and so is one with a single id that is not one, rather than answered for the others" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Series&level=Season&parentIds=$SERIES_ID,not-an-id" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"

curl -sf -X POST "$BASE/Inventory/Expand?mediaType=Series&level=Episode" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/Expand?mediaType=Series&level=Episode"
check "how far a tab is expanded is remembered" \
    "$(api 'Inventory/Schema' | field "[t['ExpandedTo'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Series'][0]")" "Episode"
check "and a tab of films can be opened down to their versions, under the name the level goes by" \
    "$(curl -s -X POST "$BASE/Inventory/Expand?mediaType=Movie&level=version" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" |
        field "json.load(sys.stdin)['Level']")/$(api 'Inventory/Schema' | field "[t['ExpandedTo'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Movie'][0]")" "Version/Version"
curl -sf -X POST "$BASE/Inventory/Expand?mediaType=Movie&level=Movie" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null ||
    refused "Inventory/Expand?mediaType=Movie&level=Movie"
check "the versions start with columns of their own, and keep the ones chosen for them" \
    "$(api 'Inventory/Items?mediaType=Movie&level=Version&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")/$(curl -sf -X POST "$BASE/Inventory/Columns?level=version" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","path"]' | field "json.load(sys.stdin)['Level']")/$(api 'Inventory/Items?mediaType=Movie&level=Version&limit=1' |
            field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" \
    "name,size,duration,sizePerHour,totalBitrate,videoCodec,resolution,videoRange,audioCodec,audioLayout,path/Version/name,path"
check "the schema says how each column is to be formatted" \
    "$(api 'Inventory/Schema' | field "','.join(sorted('%s=%s' % (c['Key'], c['Format']) for c in json.load(sys.stdin)['Columns'] if c['Key'] in ('size', 'duration', 'sizePerHour', 'dateAdded', 'played')))")" \
    "dateAdded=Date,duration=Duration,played=Boolean,size=Bytes,sizePerHour=BytesPerHour"
check "a level that does not belong is rejected" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Expand?mediaType=Movie&level=Episode" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "storing answers with a body, which the web client needs to read" \
    "$(curl -s -X POST "$BASE/Inventory/Expand?mediaType=Series&level=Season" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | field "json.load(sys.stdin)['Level']")" "Season"

for entry in "de:Größe/Stunde" "es:Tamaño/hora" "fr:Taille/heure" "it:Dimensione/ora"; do
    lang=${entry%%:*}
    expected=${entry#*:}
    check "$lang headers" \
        "$(api "Inventory/Schema?culture=$lang" | field "[c['Label'] for c in json.load(sys.stdin)['Columns'] if c['Key']=='sizePerHour'][0]")" "$expected"
done
check "an unsupported language reports the culture it was answered in" \
    "$(api 'Inventory/Schema?culture=xx-XX' | field "json.load(sys.stdin)['Culture']")" "en"
check "and a regional variant reports its language" \
    "$(api 'Inventory/Schema?culture=fr-CA' | field "json.load(sys.stdin)['Culture']")" "fr"
check "a regional variant uses its language file" \
    "$(api 'Inventory/Schema?culture=fr-CA' | field "[c['Label'] for c in json.load(sys.stdin)['Columns'] if c['Key']=='sizePerHour'][0]")" "Taille/heure"
check "german tab captions" \
    "$(api 'Inventory/Schema?culture=de-DE' | field "[t['Label'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Series'][0]")" "Serien"
check "an unknown culture falls back to english" \
    "$(api 'Inventory/Schema?culture=xx-XX' | field "[c['Label'] for c in json.load(sys.stdin)['Columns'] if c['Key']=='sizePerHour'][0]")" "Size/hour"
check "the page title is translated too" \
    "$(api 'Inventory/Schema?culture=de' | field "json.load(sys.stdin)['Strings']['Title']")" "Inventar"
check "interface strings ship with the schema" \
    "$(api 'Inventory/Schema?culture=de' | field "json.load(sys.stdin)['Strings']['Search']")" "Suche"

check "playback columns are offered" \
    "$(printf '%s\n' "$SCHEMA" | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'] if c['GroupKey']=='Playback')")" \
    "lastPlayed,everyoneLastPlayed,playCount,everyonePlayCount,played,everyonePlayed"
curl -sf -X POST "$BASE/Inventory/Columns?level=Movie" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","size","lastPlayed","playCount","played"]' >/dev/null || refused "Inventory/Columns?level=Movie"
check "an unplayed item counts no plays, which a filter and a sort can hold it by" \
    "$(api 'Inventory/Items?mediaType=Movie&limit=1' | field "json.load(sys.stdin)['Rows'][0]['Values']['playCount']")/$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"playCount","op":"le","value":0}]')" |
        field "json.load(sys.stdin)['TotalCount']")" "0/7"
check "an unplayed item is not marked played" \
    "$(api 'Inventory/Items?mediaType=Movie&limit=1' | field "json.load(sys.stdin)['Rows'][0]['Values']['played']")" "False"

MOVIE_ID=$(api 'Inventory/Items?mediaType=Movie&limit=1' | field "json.load(sys.stdin)['Rows'][0]['Id']")
play "$MOVIE_ID"
play "$(api 'Inventory/Items?mediaType=Series&level=Episode&search=Long%20Run%20S01E01' | field "json.load(sys.stdin)['Rows'][0]['Id']")"
sleep 2
check "marking an item played shows up in the table" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=played&descending=true&limit=1' | field "json.load(sys.stdin)['Rows'][0]['Values']['played']")" "True"

for episode in $(api 'Inventory/Items?mediaType=Series&level=Episode&search=Harbour%20Lights' |
    field "' '.join(r['Id'] for r in json.load(sys.stdin)['Rows'])"); do
    play "$episode"
    sleep 1
done
sleep 2
# Jellyfin keeps no playback record on a series or a season; both are folded from the episodes.
WATCHED=$(api 'Inventory/Items?mediaType=Series')
check "a series whose episodes have all been played is played" \
    "$(printf '%s\n' "$WATCHED" | named 'Harbour Lights' played)" "True"
check "and it counts the plays underneath it" \
    "$(printf '%s\n' "$WATCHED" | named 'Harbour Lights' playCount)" "3"
check "and dates itself by the last of them" \
    "$(printf '%s\n' "$WATCHED" | named 'Harbour Lights' lastPlayed)" \
    "$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=Series&search=Harbour%20Lights' | field "max(r['Values']['lastPlayed'] for r in json.load(sys.stdin)['Rows'])")"
check "a series with an episode left over is not played" \
    "$(printf '%s\n' "$WATCHED" | named 'Long Run' played)" "False"
check "though it counts the play it has" \
    "$(printf '%s\n' "$WATCHED" | named 'Long Run' playCount)" "1"
check "and of its seasons only the one played through is played" \
    "$(api "Inventory/Items?mediaType=Series&level=Season&columnLevel=Series&parentIds=$(printf '%s\n' "$WATCHED" | identify 'Long Run')" |
        field "','.join(str(r['Values']['played']) for r in json.load(sys.stdin)['Rows'])")" "True,False"
check "a season is played once its own episodes are" \
    "$(api "Inventory/Items?mediaType=Series&level=Season&columnLevel=Series&parentIds=$(printf '%s\n' "$WATCHED" | identify 'Harbour Lights')" |
        field "json.load(sys.stdin)['Rows'][0]['Values']['played']")" "True"

curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=csv" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -o "$WORK/export.csv" || refused "Inventory/Export?format=csv" GET
check "csv export carries a header and every row" \
    "$(wc -l <"$WORK/export.csv" | tr -d ' ')" "8"
check "csv export is utf-8 with the mark excel needs, and crlf line endings" \
    "$(python3 -c "
data = open('$WORK/export.csv', 'rb').read()
print('ok' if data[:3] == b'\xef\xbb\xbf' and data.count(b'\r\n') == 8 else repr(data[:16]))")" "ok"
check "a title a spreadsheet would evaluate is written as text" \
    "$(python3 -c "
import csv, io
rows = list(csv.reader(io.StringIO(open('$WORK/export.csv', encoding='utf-8-sig').read())))
print(([r[0] for r in rows[1:] if 'Formula Trap' in r[0]] or ['missing'])[0])")" "'=Formula Trap (2024)"
check "no exported cell is handed to the spreadsheet as a formula" \
    "$(python3 -c "
import csv, io, re
text = open('$WORK/export.csv', encoding='utf-8-sig').read()
bad = [c for row in csv.reader(io.StringIO(text)) for c in row
       if c[:1] in ('=', '+', '@', '-', '\t', '\r') and not re.fullmatch(r'-?[\d.,]+', c)]
print('ok' if not bad else bad)")" "ok"
# The second column, because the first one is called Name in both languages, and a semicolon
# because german numbers use the comma the fields would otherwise be split on.
check "the export follows the language it was asked for" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=csv&culture=de" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | head -1 | tr -d '\r' | cut -d';' -f2)" "Größe (B)"
check "a truth value is written in the language of the header beside it" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=csv&culture=de" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig')), delimiter=';'))
played = rows[0].index('Vollständig wiedergegeben')
values = {r[played] for r in rows[1:]}
print('ok' if 'Ja' in values and not values & {'true', 'false'} else sorted(values))")" "ok"

curl -sf -X POST "$BASE/Inventory/Columns?level=Episode" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","duration","sizePerHour"]' >/dev/null || refused "Inventory/Columns?level=Episode"
check "and writes its decimals the way that language does" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&level=Episode&format=csv&culture=de" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig')), delimiter=';'))
at = rows[0].index('Laufzeit (s)')
values = [r[at] for r in rows[1:] if r[at]]
print('ok' if values and any(',' in v for v in values) and not any('.' in v for v in values) else values)")" "ok"
check "a culture in lower case, the way jellyfin-web sends it, writes its numbers the way that language does too" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&level=Episode&format=csv&culture=de-de" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig')), delimiter=';'))
at = rows[0].index('Laufzeit (s)') if 'Laufzeit (s)' in rows[0] else None
values = [r[at] for r in rows[1:] if at is not None and r[at]]
print('ok' if values and any(',' in v for v in values) and not any('.' in v for v in values) else rows[:2])")" "ok"
check "a language whose decimal separator no spreadsheet reads writes its numbers the invariant way" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&level=Episode&format=csv&culture=ar-SA" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, re, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
values = [r[1] for r in rows[1:] if r[1]]
print('ok' if values and all(re.fullmatch(r'\d+(\.\d+)?', v) for v in values) else values)")" "ok"
for invented in x-invented root de-x-private; do
    check "a culture the runtime does not ship is answered the invariant way, not with an error: $invented" \
        "$(curl -s -w ' %{http_code}' "$BASE/Inventory/Export?mediaType=Series&level=Episode&format=csv&culture=$invented" \
            -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | tail -c 4)/$(curl -sf "$BASE/Inventory/Export?mediaType=Series&level=Episode&format=csv&culture=$invented" \
                -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | head -1 | tr -dc ',;')" " 200/,,"
done
check "while the same export in english keeps the comma between its fields" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&level=Episode&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | head -1 | tr -d '\r' | cut -d, -f2)" "Duration (s)"
# Items is second in the Series selection, Duration in the Episode one.
check "an export of an expanded level carries the columns the table is showing" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&level=Episode&columnLevel=Series&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | head -1 | tr -d '\r' | cut -d, -f2)" "Items"
check "a runtime added up from seventy-two episodes is written for a spreadsheet to show" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
at = [rows[0].index(name) for name in ('Duration (s)', 'Size/hour (B)')]
print('ok' if all(len(r[i].partition('.')[2]) <= 3 for r in rows[1:] for i in at) else rows[1:])")" "ok"
check "csv export is offered as a file" \
    "$(curl -sf -o /dev/null -D - "$BASE/Inventory/Export?mediaType=Movie&format=csv" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | grep -ci 'filename=inventory-movie.csv')" "1"
check "the versions of a tab are exported under the name of its items" \
    "$(curl -sf -o /dev/null -D - "$BASE/Inventory/Export?mediaType=Movie&level=Version&format=csv" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | grep -ci 'filename=inventory-movie-versions.csv')/$(curl -sf \
        "$BASE/Inventory/Export?mediaType=Movie&level=Version&format=csv" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
print(len(list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))) - 1)")" "1/9"
check "the books of the audiobook tab are exported under its name, their files beside them" \
    "$(curl -sf -o /dev/null -D - "$BASE/Inventory/Export?mediaType=AudioBook&level=Folder&format=csv" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | grep -ci 'filename=inventory-audiobook.csv')/$(curl -sf -o /dev/null -D - "$BASE/Inventory/Export?mediaType=AudioBook&level=AudioBook&format=csv" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | grep -ci 'filename=inventory-audiobook-files.csv')" "1/1"
curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=ods" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -o "$WORK/export.ods" ||
    refused "Inventory/Export?format=ods" GET
check "ods export opens as a spreadsheet" \
    "$(python3 -c "
import sys, zipfile
with zipfile.ZipFile('$WORK/export.ods') as book:
    names = book.namelist()
    mimetype = book.read('mimetype').decode()
    content = book.read('content.xml').decode()
    rows = content.count('<table:table-row>')
    stored = book.infolist()[0].compress_type == zipfile.ZIP_STORED
import xml.dom.minidom
xml.dom.minidom.parseString(content)
print('ok' if names[0] == 'mimetype' and stored
      and mimetype == 'application/vnd.oasis.opendocument.spreadsheet'
      and rows == 8 else f'{names[0]}/{mimetype}/{rows}/{stored}')")" "ok"
# Walked from the front, the way odf sniffers and java.util.zip read it, not via the directory.
check "the ods puts mimetype first and carries its sizes in the local headers" \
    "$(python3 -c "
data = open('$WORK/export.ods', 'rb').read()
at, seen, late = 0, [], []
while data[at:at + 4] == b'PK\\x03\\x04' and len(seen) < 20:
    flag = int.from_bytes(data[at + 6:at + 8], 'little')
    size = int.from_bytes(data[at + 18:at + 22], 'little')
    names = int.from_bytes(data[at + 26:at + 28], 'little')
    extra = int.from_bytes(data[at + 28:at + 30], 'little')
    seen.append(data[at + 30:at + 30 + names].decode('utf-8', 'replace'))
    if flag & 0x08:
        late.append(seen[-1])
        break
    at += 30 + names + extra + size
print('ok' if seen[:1] == ['mimetype'] and 'content.xml' in seen and not late else (seen, late))")" "ok"
check "every ods row carries as many cells as the header" \
    "$(python3 -c "
import re, zipfile
with zipfile.ZipFile('$WORK/export.ods') as book:
    content = book.read('content.xml').decode()
rows = re.findall(r'<table:table-row>(.*?)</table:table-row>', content, re.S)
counts = {len(re.findall(r'<table:table-cell', row)) for row in rows}
print('ok' if rows and len(counts) == 1 else sorted(counts))")" "ok"
check "the ods names its columns before its rows, which is what makes it valid odf" \
    "$(python3 -c "
import zipfile
content = zipfile.ZipFile('$WORK/export.ods').read('content.xml').decode()
print('ok' if '<table:table-column' in content
      and content.index('<table:table-column') < content.index('<table:table-row') else 'out of order')")" "ok"
check "a date and a truth value are typed too, and carry the format that shows them" \
    "$(python3 -c "
import zipfile
content = zipfile.ZipFile('$WORK/export.ods').read('content.xml').decode()
want = ['office:value-type=\"date\"', 'office:date-value=', 'office:value-type=\"boolean\"',
        'table:style-name=\"C-date\"', 'table:style-name=\"C-bool\"',
        'style:data-style-name=\"N-date\"', 'style:data-style-name=\"N-bool\"']
print('ok' if all(w in content for w in want) else [w for w in want if w not in content])")" "ok"
check "and the words beside them follow the language, the way the csv does" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=ods&culture=de" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -o "$WORK/de.ods" &&
        python3 -c "
import zipfile
content = zipfile.ZipFile('$WORK/de.ods').read('content.xml').decode()
print('ok' if '<text:p>Ja</text:p>' in content and '<text:p>true</text:p>' not in content else 'english')")" "ok"
check "ods numbers are typed as numbers, so a spreadsheet can total them" \
    "$(python3 -c "
import zipfile
with zipfile.ZipFile('$WORK/export.ods') as book:
    content = book.read('content.xml').decode()
print('ok' if 'office:value-type=\"float\"' in content else 'no typed cells')")" "ok"
check "the csv names the unit of a number in its header, having no format to show it in" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | head -1 | tr -d '\r' | cut -d, -f2-6)" \
    "Items,Size (B),Duration (s),Bitrate (bit/s),Size/hour (B)"
api 'Inventory/Items?mediaType=Series' >"$WORK/series.json"
curl -sf "$BASE/Inventory/Export?mediaType=Series&format=ods" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -o "$WORK/series.ods" ||
    refused "Inventory/Export?mediaType=Series&format=ods" GET
check "a runtime in the ods is a time, the one the table shows, counted in hours past a day" \
    "$(python3 -c "
import json, re, zipfile
content = zipfile.ZipFile('$WORK/series.ods').read('content.xml').decode()
want = {r['Values']['name']: r['Values']['duration'] for r in json.load(open('$WORK/series.json'))['Rows']}
got = {}
for row in re.findall(r'<table:table-row>(.*?)</table:table-row>', content, re.S)[1:]:
    span = re.search(r'table:style-name=\"C-duration\" office:value-type=\"time\" office:time-value=\"PT(\d+)H(\d+)M([\d.]+)S\"', row)
    if span:
        got[re.search(r'<text:p>(.*?)</text:p>', row).group(1)] = int(span[1]) * 3600 + int(span[2]) * 60 + float(span[3])
print('ok' if 'number:truncate-on-overflow=\"false\"' in content and got
      and got.keys() == {n for n, v in want.items() if v} and all(abs(got[n] - want[n]) < 0.001 for n in got) else (got, want))")" "ok"
check "while a size and a bitrate stay numbers and carry their unit in the format" \
    "$(python3 -c "
import re, zipfile
content = zipfile.ZipFile('$WORK/series.ods').read('content.xml').decode()
styled = set(re.findall(r'table:style-name=\"C-(bytes|bitrate)\" office:value-type=\"float\"', content))
units = re.findall(r'<number:number-style style:name=\"N-(bytes|bitrate)\">.*?<number:text>([^<]*)</number:text>', content)
print('ok' if styled == {'bytes', 'bitrate'} and dict(units) == {'bytes': ' B', 'bitrate': ' bit/s'} else (styled, units))")" "ok"
check "a name with a comma stays one cell, and its umlauts survive" \
    "$(python3 -c "
import csv, io
text = open('$WORK/export.csv', encoding='utf-8-sig').read()
rows = list(csv.reader(io.StringIO(text)))
wide = [r for r in rows if len(r) != len(rows[0])]
want = '\u00c4rger, \"Quoted\" & <M\u00f6vie> (2018)'
print('ok' if not wide and want in [r[0] for r in rows[1:]] else (wide, [r[0] for r in rows[1:]]))")" "ok"
check "and the same name comes back out of the spreadsheet" \
    "$(python3 -c "
import xml.dom.minidom, zipfile
with zipfile.ZipFile('$WORK/export.ods') as book:
    doc = xml.dom.minidom.parseString(book.read('content.xml'))
cells = [n.firstChild.nodeValue for n in doc.getElementsByTagName('text:p') if n.firstChild]
print('ok' if '\u00c4rger, \"Quoted\" & <M\u00f6vie> (2018)' in cells else cells)")" "ok"
# Name is what an unsorted export falls back to, so sorting on it proves nothing.
check "the export follows the sort the table was showing" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=csv&sortBy=size&descending=true" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
print(rows[1][0])")" "Blue Harbour (2021)"
check "a date is written the one way every spreadsheet reads, whatever the language" \
    "$(for lang in en de; do curl -sf "$BASE/Inventory/Export?mediaType=Movie&columnLevel=Video&format=csv&culture=$lang" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, re, sys
text = sys.stdin.buffer.read().decode('utf-8-sig')
rows = list(csv.reader(io.StringIO(text), delimiter=';' if text.split('\n')[0].count(';') else ','))
print('ok' if len(rows) > 1 and all(re.fullmatch(r'\d{4}-\d{2}-\d{2}', r[-1]) for r in rows[1:]) else rows[1:])"; done | sort -u)" "ok"
check "and the spreadsheet types it that way too" \
    "$(python3 -c "
import re, zipfile
content = zipfile.ZipFile('$WORK/export.ods').read('content.xml').decode()
days = re.findall(r'office:date-value=\"([^\"]*)\"', content)
print('ok' if days and all(re.fullmatch(r'\d{4}-\d{2}-\d{2}', d) for d in days) else days)")" "ok"
check "a sort column that names nothing is refused by the export too" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Export?mediaType=Movie&format=csv&sortBy=siez" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "the format is read whatever its case" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Export?mediaType=Movie&format=CSV" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "200"
check "a spreadsheet is offered as one, named after the level it lists" \
    "$(curl -sf -o /dev/null -D- "$BASE/Inventory/Export?mediaType=Series&level=Episode&format=ods" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | tr -d '\r' |
        grep -ci -e '^content-type: application/vnd.oasis.opendocument.spreadsheet$' -e 'filename=inventory-episode.ods')" "2"
check "an export tells the browser how long it is going to be" \
    "$(curl -sf -o /dev/null -D- "$BASE/Inventory/Export?mediaType=Movie&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | grep -ci '^content-length:')" "1"
check "and so does the spreadsheet" \
    "$(curl -sf -o /dev/null -D- "$BASE/Inventory/Export?mediaType=Movie&format=ods" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | grep -ci '^content-length:')" "1"
check "an unknown export format is rejected" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Export?mediaType=Movie&format=pdf" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"

check "the configuration page is served, so a missing resource cannot pass unnoticed" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/web/ConfigurationPage?name=Inventory" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "200"
check "the configuration page carries the table it is supposed to draw" \
    "$(curl -sf "$BASE/web/ConfigurationPage?name=Inventory" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | grep -c 'id="invBody"')" "1"
check "the table has its own entry in the dashboard sidebar" \
    "$(curl -sf "$BASE/web/ConfigurationPages?enableInMainMenu=true" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" |
        field "[p['DisplayName'] for p in json.load(sys.stdin) if p['Name'] == 'Inventory']")" "['Inventory']"
menu() {
    curl -sf "$BASE/web/ConfigurationPages?enableInMainMenu=true" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" \
        -H "Accept-Language: $1" | field "[p['DisplayName'] for p in json.load(sys.stdin) if p['Name'] == 'Inventory'][0]"
}
check "and its name is worded in the language the browser asks in, by the weight it gives each one" \
    "$(menu 'de-DE,de;q=0.9,en;q=0.8')/$(menu 'de;q=0.3, fr;q=0.9')/$(menu 'nl,en-GB;q=0.5')" "Inventar/Inventaire/Inventory"
check "english asked for first is not passed over for a language further down, nor is one that was ruled out taken" \
    "$(menu 'en-US,en;q=0.9,de;q=0.8')/$(menu 'nl,de;q=0')" "Inventory/Inventory"
check "a language the plugin does not have is passed over for the next one the browser asks in" "$(menu 'nl,de;q=0.9')" "Inventar"

# The rows are cached per user, so a second administrator has to see his own playback and not
# the one the first has just written.
SECOND=$(curl -sf -X POST "$BASE/Users/New" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '{"Name":"second","Password":"secondtest"}')
SECOND_ID=$(printf '%s\n' "$SECOND" | field "json.load(sys.stdin)['Id']")
printf '%s\n' "$SECOND" | python3 -c "
import json, sys
policy = json.load(sys.stdin)['Policy']
policy['IsAdministrator'] = True
print(json.dumps(policy))" >"$WORK/policy.json"
curl -sf -X POST "$BASE/Users/$SECOND_ID/Policy" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" \
    -H "$JSON" -d @"$WORK/policy.json" >/dev/null || refused "Users/$SECOND_ID/Policy"
SECOND_TOKEN=$(curl -sf -X POST "$BASE/Users/AuthenticateByName" -H "$JSON" -H "$CLIENT" \
    -d '{"Username":"second","Pw":"secondtest"}' | field "json.load(sys.stdin)['AccessToken']")
check "playback belongs to whoever asks, not to whoever played it" \
    "$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&sortBy=played&descending=true&limit=1" \
        -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"" |
        field "json.load(sys.stdin)['Rows'][0]['Values']['played']")" "False"

curl -sf -X POST "$BASE/Inventory/Columns?level=Movie" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","size","played","everyonePlayCount","everyoneLastPlayed","everyonePlayed"]' >/dev/null || refused "Inventory/Columns?level=Movie"
SHARED=$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&sortBy=everyonePlayCount&descending=true&limit=1" \
    -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"")
check "the count across all users holds a play the asking user did not make" \
    "$(printf '%s\n' "$SHARED" | field "json.load(sys.stdin)['Rows'][0]['Values']['everyonePlayCount']")" "1"
check "and dates it, though the asking user has played nothing" \
    "$(printf '%s\n' "$SHARED" | field "json.load(sys.stdin)['Rows'][0]['Values']['everyoneLastPlayed'] is not None")" "True"
play "$MOVIE_ID" "$SECOND_TOKEN" "$SECOND_ID"
BOTH_PLAYED=$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&sortBy=everyonePlayCount&descending=true&limit=1" \
    -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"")
check "a second user playing the same film adds to it" \
    "$(printf '%s\n' "$BOTH_PLAYED" | field "json.load(sys.stdin)['Rows'][0]['Values']['everyonePlayCount']")" "2"
check "and both count as having played it to the end" \
    "$(printf '%s\n' "$BOTH_PLAYED" | field "json.load(sys.stdin)['Rows'][0]['Values']['everyonePlayed']")" "2"
check "and it is dated by the later of the two plays" \
    "$(printf '%s\n' "$BOTH_PLAYED" | field "json.load(sys.stdin)['Rows'][0]['Values']['everyoneLastPlayed'][:19]")" \
    "$(curl -sf "$BASE/Items/$MOVIE_ID?userId=$SECOND_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" |
        field "json.load(sys.stdin)['UserData']['LastPlayedDate'][:19]")"
TWO_CUTS=$(api 'Inventory/Items?mediaType=Movie&search=Two%20Cuts' | field "json.load(sys.stdin)['Rows'][0]['Id']")
play "$(curl -sf "$BASE/Items/$TWO_CUTS?userId=$USER_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" |
    field "[s['Id'] for s in json.load(sys.stdin)['MediaSources'] if 'Directors' in s['Name']][0]")" "$SECOND_TOKEN" "$SECOND_ID"
check "a film played in its second cut counts and dates that play, which jellyfin keeps on the cut" \
    "$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&search=Two%20Cuts" -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"" |
        field "(lambda v: '%s/%s/%s' % (v['played'], v['everyonePlayCount'], v['everyoneLastPlayed'] is not None))(json.load(sys.stdin)['Rows'][0]['Values'])")" \
    "True/1/True"
check "and the row of that cut counts the play, while jellyfin marks every cut of the film played" \
    "$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&level=Version&parentIds=$TWO_CUTS&columnLevel=Movie" -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"" |
        field "','.join('%s=%s/%s' % (r['Values']['name'], r['Values']['played'], r['Values']['everyonePlayCount']) for r in json.load(sys.stdin)['Rows'])")" \
    "Two Cuts (2019)=True/0,Two Cuts (2019) - Directors Cut=True/1"
curl -sf -X POST "$BASE/Auth/Keys?app=inventory-test" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Auth/Keys"
KEY=$(curl -sf "$BASE/Auth/Keys" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" |
    field "[k['AccessToken'] for k in json.load(sys.stdin)['Items'] if k['AppName']=='inventory-test'][0]")
check "an api key is nobody's, so it reads the totals and no playback of its own" \
    "$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&sortBy=everyonePlayCount&descending=true&limit=1" \
        -H "Authorization: MediaBrowser Token=\"$KEY\"" |
        field "(lambda v: '%s/%s' % (v['played'], v['everyonePlayCount']))(json.load(sys.stdin)['Rows'][0]['Values'])")" "None/2"

curl -sf -X POST "$BASE/Inventory/Columns?level=MusicVideo" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","series","collections","playlists"]' >/dev/null ||
    refused "Inventory/Columns?level=MusicVideo"
targets() {
    curl -s -X POST "$BASE/Inventory/Targets" -H "Authorization: MediaBrowser Token=\"${2:-$TOKEN}\"" -H "$JSON" -d "$1"
}
outcome() { field "(lambda d: '%s/%s/%s' % (d['Name'], d['Count'], d['Skipped']))(json.load(sys.stdin))"; }
listed() { api "Inventory/Items?mediaType=$1&columnLevel=MusicVideo" | named "$2" "$3"; }
BLUE=$(api 'Inventory/Items?mediaType=Movie' | identify 'Blue Harbour (2021)')
SIGNAL=$(api 'Inventory/Items?mediaType=Movie' | identify 'Night Signal (2023)')
DOUBLE=$(api 'Inventory/Items?mediaType=Movie' | identify 'Double Cut (2022)')
TRACK=$(api 'Inventory/Items?mediaType=MusicAlbum&level=Audio' | identify 'Track 1')
PHOTO=$(api 'Inventory/Items?mediaType=Photo' | identify 'Beach')
BOOK=$(api 'Inventory/Items?mediaType=Book' | identify 'The Fixture Manual')
ALL_EPISODES=$(api 'Inventory/Items?mediaType=Series&level=Episode')
LONG_FIRST=$(printf '%s\n' "$ALL_EPISODES" | identify 'Long Run S01E01')
PATCHY=$(printf '%s\n' "$ALL_EPISODES" | field "json.dumps([r['Id'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name'].startswith('Patchy')])")

check "each tab says what its rows can be added to, the way jellyfin-web offers it" \
    "$(api 'Inventory/Schema' | field "' '.join('%s=%s' % (t['MediaType'], ','.join(t['Targets'])) for t in json.load(sys.stdin)['MediaTypes'])")" \
    "Movie=Collection,Playlist Series=Collection,Playlist MusicAlbum=Collection,Playlist Book=Collection AudioBook=Collection,Playlist Photo="
check "a server without collections or playlists offers none" \
    "$(api 'Inventory/Targets' | field "(lambda d: '%s/%s' % (d['Collections'], d['Playlists']))(json.load(sys.stdin))")" "[]/[]"
check "a film in no collection names none" "$(listed Movie 'Blue Harbour (2021)' collections)" "None"

scanned() { api 'ScheduledTasks' | field "[str(t.get('LastExecutionResult')) + t['State'] for t in json.load(sys.stdin) if t['Key'] == 'RefreshLibrary'][0]"; }
settled
UNSCANNED=$(scanned)
SHELF=$(targets "{\"Kind\":\"Collection\",\"Name\":\" Inventory Shelf 10 \",\"Ids\":[\"$BLUE\",\"$SERIES_ID\",\"$TRACK\",\"$PHOTO\"]}")
SHELF_ID=$(printf '%s\n' "$SHELF" | field "json.load(sys.stdin)['Id']")
api 'Library/VirtualFolders' >"$WORK/libraries.json"
curl -sf -X POST "$BASE/Library/VirtualFolders/LibraryOptions" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d "$(OFFLINE="$OFFLINE" python3 -c "
import json, os, sys
library = [f for f in json.load(open(sys.argv[1])) if f['CollectionType'] == 'boxsets'][0]
print(json.dumps({'Id': library['ItemId'], 'LibraryOptions': library['LibraryOptions'] | json.loads(os.environ['OFFLINE'])['LibraryOptions']}))" "$WORK/libraries.json")" \
    >/dev/null || refused "Library/VirtualFolders/LibraryOptions"
check "a new collection takes the film and the series picked, under the name typed, and skips a track and a photo" \
    "$(printf '%s\n' "$SHELF" | outcome)" "Inventory Shelf 10/2/2"
check "and the table names it on the next call" "$(listed Movie 'Blue Harbour (2021)' collections)" "Inventory Shelf 10"
check "a series in a collection names it, and its episodes, which are not in it themselves, do not" \
    "$(listed Series 'Harbour Lights' collections)/$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=MusicVideo' |
        named 'Harbour Lights S01E01' collections)" "Inventory Shelf 10/None"
check "and jellyfin holds both in it" \
    "$(api "Items?parentId=$SHELF_ID&userId=$USER_ID" | field "json.load(sys.stdin)['TotalRecordCount']")" "2"
check "and locks it, as jellyfin-web does, so a collection on TMDb of the same name cannot take it over" \
    "$(api "Items/$SHELF_ID?userId=$USER_ID" | field "json.load(sys.stdin).get('LockData')")" "True"
check "the first collection gets the one library jellyfin keeps them in, and sets off no scan of every library, which can empty it" \
    "$(field "len([f for f in json.load(open('$WORK/libraries.json')) if f['CollectionType'] == 'boxsets'])" </dev/null)/$(scanned)" "1/$UNSCANNED"
check "adding to a collection counts only what it did not hold yet" \
    "$(targets "{\"Kind\":\"Collection\",\"Id\":\"$SHELF_ID\",\"Ids\":[\"$BLUE\",\"$SIGNAL\"]}" | outcome)" "Inventory Shelf 10/1/0"
check "every row a filtered listing matches goes in, less the rows left out" \
    "$(targets "$(python3 -c "
import json, sys
print(json.dumps({'Kind': 'Collection', 'Name': 'Inventory Shelf 9', 'All': {
    'MediaType': 'Movie', 'Filters': json.dumps([{'column': 'collections', 'op': 'contains', 'value': 'shelf 10'}]),
    'Except': [sys.argv[1]]}}))" "$SIGNAL")" | outcome)" "Inventory Shelf 9/1/0"
check "a film in two collections names both, in the order their numbers go" \
    "$(listed Movie 'Blue Harbour (2021)' collections)" "Inventory Shelf 9, Inventory Shelf 10"
check "a new collection named like one there is goes into that one" \
    "$(targets "{\"Kind\":\"Collection\",\"Name\":\"inventory shelf 10\",\"Ids\":[\"$DOUBLE\"]}" |
        field "(lambda d: '%s/%s' % (d['Id'] == '$SHELF_ID', d['Count']))(json.load(sys.stdin))")/$(listed Movie 'Double Cut (2022)' collections)" \
    "True/1/Inventory Shelf 10"
refusal() { curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Targets" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$1"; }
check "a new collection or playlist named with a dot in front, a folder jellyfin hides, is refused" \
    "$(refusal "{\"Kind\":\"Collection\",\"Name\":\" .hack\",\"Ids\":[\"$BLUE\"]}")/$(refusal "{\"Kind\":\"Playlist\",\"Name\":\"..\",\"Ids\":[\"$BLUE\"]}")" "400/400"
check "a name with a character jellyfin cannot write into its file is refused, while a tab can stay" \
    "$(refusal "{\"Kind\":\"Collection\",\"Name\":\"Bell\\u0007Ring\",\"Ids\":[\"$BLUE\"]}")/$(refusal "{\"Kind\":\"Collection\",\"Name\":\"inventory\\tshelf 10\",\"Ids\":[\"$TRACK\"]}")" "400/200"
check "and an emoji, which takes two characters, is not such a character" \
    "$(curl -s -X POST "$BASE/Inventory/Targets" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
        -d "{\"Kind\":\"Collection\",\"Name\":\"Shelf \\ud83c\\udfac\",\"Ids\":[\"$PHOTO\"]}" | field "json.load(sys.stdin)")" \
    "None of the items can go into a collection."
check "a new collection or playlist that none of the picked items can go into is refused rather than made empty" \
    "$(refusal "{\"Kind\":\"Collection\",\"Name\":\"Inventory Nothing\",\"Ids\":[\"$TRACK\",\"$PHOTO\"]}")/$(refusal "{\"Kind\":\"Playlist\",\"Name\":\"Inventory Nothing\",\"Ids\":[\"$PHOTO\"]}")" "422/422"
check "a collection is found among the others a film is in" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"collections","op":"eq","value":"inventory shelf 9"}]')" | names)" \
    "Blue Harbour (2021)"
check "the collections are offered by name, in the order their numbers go" \
    "$(api 'Inventory/Targets' | field "','.join(c['Name'] for c in json.load(sys.stdin)['Collections'])")" "Inventory Shelf 9,Inventory Shelf 10"
check "taking items out of a collection counts those it held, and skips a photo" \
    "$(targets "{\"Kind\":\"Collection\",\"Remove\":true,\"Id\":\"$SHELF_ID\",\"Ids\":[\"$BLUE\",\"$DOUBLE\",\"$TWO_CUTS\",\"$PHOTO\"]}" | outcome)" \
    "Inventory Shelf 10/2/1"
check "and the table drops its name" "$(listed Movie 'Blue Harbour (2021)' collections)" "Inventory Shelf 9"
TRACK_SHELF=$(curl -sf -X POST "$BASE/Collections?name=Inventory%20Tracks&ids=$TRACK" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" |
    field "json.load(sys.stdin)['Id']")
check "a track jellyfin put into a collection comes out of it again" \
    "$(targets "{\"Kind\":\"Collection\",\"Remove\":true,\"Id\":\"$TRACK_SHELF\",\"Ids\":[\"$TRACK\"]}" | outcome)" "Inventory Tracks/1/0"
# Jellyfin rewrites the collection's folder after a removal, and a delete that meets it finds the folder not empty.
i=0
until curl -sf -X DELETE "$BASE/Items/$TRACK_SHELF" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null; do
    i=$((i + 1))
    [ "$i" -lt 5 ] || refused "Items/$TRACK_SHELF" DELETE
    sleep 1
done

MIX=$(targets "{\"Kind\":\"Playlist\",\"Name\":\"Inventory Mix\",\"Ids\":[\"$SERIES_ID\",\"$SIGNAL\",\"$BOOK\",\"$PHOTO\"]}")
MIX_ID=$(printf '%s\n' "$MIX" | field "json.load(sys.stdin)['Id']")
check "a new playlist takes the episodes of a series and a film, and skips a book and a photo" \
    "$(printf '%s\n' "$MIX" | outcome)" "Inventory Mix/4/2"
check "and the table names it on the film, the series, its season and an episode" \
    "$(listed Movie 'Night Signal (2023)' playlists)/$(listed Series 'Harbour Lights' playlists)/$(api 'Inventory/Items?mediaType=Series&level=Season&columnLevel=MusicVideo' |
        field "[r['Values']['playlists'] for r in json.load(sys.stdin)['Rows'] if r['Values']['series']=='Harbour Lights'][0]")/$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=MusicVideo' |
            named 'Harbour Lights S01E02' playlists)" "Inventory Mix/Inventory Mix/Inventory Mix/Inventory Mix"
check "adding the series again adds only the episode beside it that the playlist did not hold" \
    "$(targets "{\"Kind\":\"Playlist\",\"Id\":\"$MIX_ID\",\"Ids\":[\"$SERIES_ID\",\"$LONG_FIRST\"]}" | outcome)" "Inventory Mix/1/0"
check "which leaves every episode in it once" \
    "$(api "Playlists/$MIX_ID/Items?userId=$USER_ID" | field "(lambda ids: '%s/%s' % (len(ids), len(set(ids))))([i['Id'] for i in json.load(sys.stdin)['Items']])")" "5/5"
check "a series with one episode in a playlist names it" "$(listed Series 'Long Run' playlists)" "Inventory Mix"
check "a listing filtered on the caller's playlists picks the episode none of them holds" \
    "$(targets "$(python3 -c "
import json, sys
print(json.dumps({'Kind': 'Playlist', 'Name': 'Another Mix', 'All': {
    'MediaType': 'Series', 'Level': 'Episode', 'Filters': json.dumps([{'column': 'playlists', 'op': 'empty'}]),
    'Except': json.loads(sys.argv[1])}}))" "$PATCHY")" | outcome)" "Another Mix/1/0"
check "and a series lists every playlist its episodes are in" "$(listed Series 'Long Run' playlists)" "Another Mix, Inventory Mix"
check "a playlist is found among the others a series is in" \
    "$(api "Inventory/Items?mediaType=Series&filters=$(filtered '[{"column":"playlists","op":"eq","value":"inventory mix"}]')" | names)" \
    "Harbour Lights,Long Run"
check "the caller's playlists are offered by name" \
    "$(api 'Inventory/Targets' | field "','.join(p['Name'] for p in json.load(sys.stdin)['Playlists'])")" "Another Mix,Inventory Mix"
held() {
    curl -s -X POST "$BASE/Inventory/Targets/Held" -H "Authorization: MediaBrowser Token=\"${2:-$TOKEN}\"" -H "$JSON" -d "$1" |
        field "(lambda d: '%s/%s' % (','.join(c['Name'] for c in d['Collections']), None if d.get('Playlists') is None else ','.join(p['Name'] for p in d['Playlists'])))(json.load(sys.stdin))"
}
check "what holds a pick is the collections it is in and the playlists that hold what it plays" \
    "$(held "{\"Ids\":[\"$BLUE\",\"$SERIES_ID\"]}")" "Inventory Shelf 9,Inventory Shelf 10/Inventory Mix"
check "a search that finds a series and its episodes asks for the series" \
    "$(held '{"All":{"MediaType":"Series","Search":"Long Run"}}')" "/Another Mix,Inventory Mix"
check "a photo is held by nothing, and an api key hears of no playlist" \
    "$(held "{\"Ids\":[\"$PHOTO\"]}")|$(held "{\"Ids\":[\"$BLUE\"]}" "$KEY")" "/|Inventory Shelf 9/None"
check "asking what holds nothing is refused" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Targets/Held" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '{"Ids":[]}')" "400"
check "taking a series out of a playlist takes out each of its episodes" \
    "$(targets "{\"Kind\":\"Playlist\",\"Remove\":true,\"Id\":\"$MIX_ID\",\"Ids\":[\"$SERIES_ID\"]}" | outcome)" "Inventory Mix/3/0"
check "and the series names it no longer" "$(listed Series 'Harbour Lights' playlists)" "None"

for bad in "{\"Kind\":\"Shelf\",\"Name\":\"Odd\",\"Ids\":[\"$BLUE\"]}" \
    "{\"Kind\":\"Collection\",\"Id\":\"$SHELF_ID\",\"Name\":\"Both\",\"Ids\":[\"$BLUE\"]}" \
    "{\"Kind\":\"Collection\",\"Ids\":[\"$BLUE\"]}" \
    "{\"Kind\":\"Collection\",\"Remove\":true,\"Name\":\"Gone\",\"Ids\":[\"$BLUE\"]}" \
    "{\"Kind\":\"Collection\",\"Name\":\"   \",\"Ids\":[\"$BLUE\"]}" \
    "{\"Kind\":\"Collection\",\"Name\":\"Empty\",\"Ids\":[]}" \
    "{\"Kind\":\"Collection\",\"Name\":\"Empty\",\"All\":{\"MediaType\":\"Movie\",\"Search\":\"matches nothing\"}}" \
    "{\"Kind\":\"Collection\",\"Name\":\"Lost\",\"All\":{\"MediaType\":\"Nonsense\"}}" \
    "{\"Kind\":\"Collection\",\"Name\":\"Lost\",\"All\":{\"MediaType\":\"Movie\",\"Filters\":\"not json\"}}" \
    "{\"Kind\":\"Playlist\",\"Id\":\"$MIX_ID\",\"Ids\":[\"not-an-id\"]}"; do
    check "a request that cannot be carried out is refused: $bad" \
        "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Targets" \
            -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$bad")" "400"
done
check "and so is a playlist for an api key, which is nobody's, or one another user owns" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Targets" -H "Authorization: MediaBrowser Token=\"$KEY\"" -H "$JSON" \
        -d "{\"Kind\":\"Playlist\",\"Name\":\"Keyed\",\"Ids\":[\"$BLUE\"]}")/$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Targets" \
            -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"" -H "$JSON" -d "{\"Kind\":\"Playlist\",\"Id\":\"$MIX_ID\",\"Ids\":[\"$BLUE\"]}")" "400/400"
check "a target that does not exist is not found, nor is a playlist named as a collection" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Targets" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
        -d "{\"Kind\":\"Collection\",\"Id\":\"0123456789abcdef0123456789abcdef\",\"Ids\":[\"$BLUE\"]}")/$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Targets" \
            -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "{\"Kind\":\"Collection\",\"Id\":\"$MIX_ID\",\"Ids\":[\"$BLUE\"]}")" "404/404"
check "an api key is offered every collection and no playlist, refused requests having created nothing" \
    "$(curl -sf "$BASE/Inventory/Targets" -H "Authorization: MediaBrowser Token=\"$KEY\"" |
        field "(lambda d: '%s/%s' % (len(d['Collections']), d.get('Playlists')))(json.load(sys.stdin))")" "2/None"
check "nor reads a playlist on a row" \
    "$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&columnLevel=MusicVideo" -H "Authorization: MediaBrowser Token=\"$KEY\"" |
        named 'Night Signal (2023)' playlists)" "None"
check "another administrator is not offered a playlist that is not his, nor sees it on a row" \
    "$(curl -sf "$BASE/Inventory/Targets" -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"" | field "json.load(sys.stdin)['Playlists']")/$(curl -sf \
        "$BASE/Inventory/Items?mediaType=Movie&columnLevel=MusicVideo" -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"" |
        named 'Night Signal (2023)' playlists)" "[]/None"
shared() {
    curl -sf -X POST "$BASE/Playlists" -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"" -H "$JSON" \
        -d "{\"Name\":\"$1\",\"Ids\":[\"$BLUE\"],\"UserId\":\"$SECOND_ID\",\"IsPublic\":$2,\"Users\":$3}" | field "json.load(sys.stdin)['Id']"
}
READ_ONLY=$(shared 'Shared Read' false "[{\"UserId\":\"$USER_ID\",\"CanEdit\":false}]")
EDITABLE=$(shared 'Shared Edit' false "[{\"UserId\":\"$USER_ID\",\"CanEdit\":true}]")
OPEN=$(shared 'Open Mix' true '[]')
check "of another user's playlists only the one shared for editing is offered and named on a row, not one shared to read or open to all" \
    "$(api 'Inventory/Targets' | field "','.join(p['Name'] for p in json.load(sys.stdin)['Playlists'])")|$(listed Movie 'Blue Harbour (2021)' playlists)" \
    "Another Mix,Inventory Mix,Shared Edit|Shared Edit"
check "and only that one takes items" \
    "$(for shared in "$READ_ONLY" "$OPEN" "$EDITABLE"; do curl -s -o /dev/null -w '%{http_code} ' -X POST "$BASE/Inventory/Targets" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "{\"Kind\":\"Playlist\",\"Id\":\"$shared\",\"Ids\":[\"$SIGNAL\"]}"; done)" "400 400 200 "
check "an item that does not exist counts as skipped for a playlist too" \
    "$(targets "{\"Kind\":\"Playlist\",\"Id\":\"$MIX_ID\",\"Ids\":[\"0123456789abcdef0123456789abcdef\",\"$BLUE\"]}" | outcome)" "Inventory Mix/1/1"
HARBOUR_FIRST=$(printf '%s\n' "$ALL_EPISODES" | identify 'Harbour Lights S01E01')
check "a series picked with one of its episodes adds that episode once" \
    "$(targets "{\"Kind\":\"Playlist\",\"Name\":\"Inventory Twice\",\"Ids\":[\"$SERIES_ID\",\"$HARBOUR_FIRST\"]}" | outcome)" "Inventory Twice/3/0"
check "items picked by hand go in beside a whole listing" \
    "$(targets "{\"Kind\":\"Collection\",\"Name\":\"Inventory Pile\",\"Ids\":[\"$BLUE\"],\"All\":{\"MediaType\":\"Series\",\"Search\":\"Patchy\"}}" | outcome)" \
    "Inventory Pile/2/0"
CUT=$(api "Inventory/Items?mediaType=Movie&level=Version&parentIds=$DOUBLE" | field "json.load(sys.stdin)['Rows'][-1]['Id']")
check "a version picked goes in as its film, once beside the film itself, and the film names the collection" \
    "$(targets "{\"Kind\":\"Collection\",\"Name\":\"Inventory Cuts\",\"Ids\":[\"$CUT\",\"$DOUBLE\"]}" | outcome)|$(listed Movie 'Double Cut (2022)' collections | tr ',' '\n' | grep -c 'Inventory Cuts')" \
    "Inventory Cuts/1/0|1"
check "and what holds a version is what holds its film" \
    "$(held "{\"Ids\":[\"$CUT\"]}" | cut -d/ -f1 | tr ',' '\n' | grep -c 'Inventory Cuts')" "1"
check "a listing of versions picked whole puts each film in once" \
    "$(targets '{"Kind":"Collection","Name":"Inventory Every Cut","All":{"MediaType":"Movie","Level":"Version","Search":"Cut"}}' | outcome)" "Inventory Every Cut/2/0"

LONG_RUN=$(api 'Inventory/Items?mediaType=Series' | identify 'Long Run')
check "a series left out of a search that also finds its seasons leaves the seasons in" \
    "$(targets "{\"Kind\":\"Collection\",\"Name\":\"Inventory Seasons\",\"All\":{\"MediaType\":\"Series\",\"Search\":\"Long Run\",\"Except\":[\"$LONG_RUN\"]}}" | outcome)|$(api 'Inventory/Items?mediaType=Series&level=Season&columnLevel=MusicVideo' |
        field "','.join(str(r['Values'].get('collections')) for r in json.load(sys.stdin)['Rows'] if r['Values']['series']=='Long Run')")" \
    "Inventory Seasons/2/0|Inventory Seasons,Inventory Seasons"
check "and what holds that selection is what holds the seasons" \
    "$(held "{\"All\":{\"MediaType\":\"Series\",\"Search\":\"Long Run\",\"Except\":[\"$LONG_RUN\"]}}")" "Inventory Seasons/Another Mix,Inventory Mix"
check "an episode left out does not come back in through its series, nor count toward what holds it" \
    "$(targets "{\"Kind\":\"Playlist\",\"Name\":\"Inventory Run\",\"All\":{\"MediaType\":\"Series\",\"Search\":\"Long Run\",\"Except\":[\"$LONG_FIRST\"]}}" | outcome)|$(held \
        "{\"All\":{\"MediaType\":\"Series\",\"Search\":\"Long Run\",\"Except\":[\"$LONG_FIRST\"]}}")" "Inventory Run/1/0|/Another Mix,Inventory Run"

AC=$(targets "{\"Kind\":\"Collection\",\"Name\":\"AC/DC\",\"Ids\":[\"$BLUE\"]}" | field "json.load(sys.stdin)['Id']")
check "a new collection whose name makes the folder of one there is goes into that one" \
    "$(targets "{\"Kind\":\"Collection\",\"Name\":\"AC:DC\",\"Ids\":[\"$DOUBLE\"]}" | outcome)|$(api "Items?parentId=$AC&userId=$USER_ID" | field "json.load(sys.stdin)['TotalRecordCount']")" \
    "AC/DC/1/0|2"
# Locked, or the refresh Jellyfin queued for the add above can write the old name back over it.
edit "$AC" '{"Name": "Highway", "LockedFields": ["Name"]}'
check "and so does one named like a collection was before it was renamed" \
    "$(targets "{\"Kind\":\"Collection\",\"Name\":\"AC DC\",\"Ids\":[\"$SIGNAL\"]}" | outcome)|$(api "Items?parentId=$AC&userId=$USER_ID" | field "json.load(sys.stdin)['TotalRecordCount']")" \
    "Highway/1/0|3"
LONG_NAME=$(python3 -c "print('ä' * 130)")
check "a name too long for a folder is refused, for a collection and for a playlist" \
    "$(for kind in Collection Playlist; do curl -s -o /dev/null -w '%{http_code} ' -X POST "$BASE/Inventory/Targets" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "{\"Kind\":\"$kind\",\"Name\":\"$LONG_NAME\",\"Ids\":[\"$BLUE\"]}"; done)" "400 400 "

RACE=$(targets "{\"Kind\":\"Playlist\",\"Name\":\"Inventory Race\",\"Ids\":[\"$BLUE\"]}" | field "json.load(sys.stdin)['Id']")
RACK=$(targets "{\"Kind\":\"Collection\",\"Name\":\"Inventory Rack\",\"Ids\":[\"$BLUE\"]}" | field "json.load(sys.stdin)['Id']")
for item in "$SERIES_ID" "$LONG_RUN" "$SIGNAL" "$DOUBLE" "$TWO_CUTS"; do
    targets "{\"Kind\":\"Playlist\",\"Id\":\"$RACE\",\"Ids\":[\"$SERIES_ID\",\"$LONG_RUN\"]}" >/dev/null &
    targets "{\"Kind\":\"Collection\",\"Id\":\"$RACK\",\"Ids\":[\"$item\"]}" >/dev/null &
done
wait
check "requests that arrive together add each entry once and lose none" \
    "$(api "Playlists/$RACE/Items?userId=$USER_ID" | field "(lambda ids: '%s/%s' % (len(ids), len(set(ids))))([i['Id'] for i in json.load(sys.stdin)['Items']])")|$(api \
        "Items?parentId=$RACK&userId=$USER_ID" | field "json.load(sys.stdin)['TotalRecordCount']")" "6/6|6"
ORDER=$(targets "{\"Kind\":\"Playlist\",\"Name\":\"Inventory Order\",\"Ids\":[\"$LONG_RUN\",\"$ALBUM_ID\",\"$DISC_BOOK\"]}" | field "json.load(sys.stdin)['Id']")
check "a series, an album and a book on two discs go into a playlist in the order their tabs list them" \
    "$(api "Playlists/$ORDER/Items?userId=$USER_ID" | field "','.join(i['Name'] for i in json.load(sys.stdin)['Items'])")" \
    "Long Run S01E01,Long Run S02E01,Track 1,Track 2,Disc 1 Part 1,Disc 1 Part 2,Disc 2 Part 1"
curl -sf -X POST "$BASE/Inventory/Columns?level=Series" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","playCount","everyonePlayCount","everyonePlayed"]' >/dev/null || refused "Inventory/Columns?level=Series"
play "$(api 'Inventory/Items?mediaType=Series&level=Episode&search=Long%20Run%20S02E01' | field "json.load(sys.stdin)['Rows'][0]['Id']")" \
    "$SECOND_TOKEN" "$SECOND_ID"
WHOLE=$(curl -sf "$BASE/Inventory/Items?mediaType=Series" \
    -H "Authorization: MediaBrowser Token=\"$SECOND_TOKEN\"")
check "a series totals the plays of its episodes across all users" \
    "$(printf '%s\n' "$WHOLE" | named 'Harbour Lights' everyonePlayCount)" "3"
check "while its own column stays with the user asking" \
    "$(printf '%s\n' "$WHOLE" | named 'Harbour Lights' playCount)" "0"
check "a series counts the user who has played every episode of it" \
    "$(printf '%s\n' "$WHOLE" | named 'Harbour Lights' everyonePlayed)" "1"
check "and nobody where each user has played a different part of it" \
    "$(printf '%s\n' "$WHOLE" | field "(lambda v: '%s/%s' % (v['everyonePlayed'], v['everyonePlayCount']))([r['Values'] for r in json.load(sys.stdin)['Rows'] if r['Values']['name']=='Long Run'][0])")" "0/2"

# Nothing tells a plugin that an account is gone, so the totals have to notice by themselves.
curl -sf -X DELETE "$BASE/Users/$SECOND_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Users/$SECOND_ID" DELETE
check "a deleted account stops counting toward the totals" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=everyonePlayCount&descending=true&limit=1' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['everyonePlayCount']")" "1"

# Sixty-five accounts, because the count was a bitmask once and stopped at sixty-four.
CROWD=0
while [ "$CROWD" -lt 65 ]; do
    EXTRA=$(curl -sf -X POST "$BASE/Users/New" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
        -d "{\"Name\":\"crowd$CROWD\",\"Password\":\"crowdtest\"}" | field "json.load(sys.stdin)['Id']")
    case "$EXTRA" in "" | "<unparseable>")
        echo "could not create crowd$CROWD" >&2
        exit 1
        ;;
    esac
    curl -sf -X POST "$BASE/Users/$EXTRA/PlayedItems/$MOVIE_ID" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '{}' >/dev/null ||
        refused "Users/$EXTRA/PlayedItems/$MOVIE_ID"
    CROWD=$((CROWD + 1))
done
check "a film every account has played is counted past sixty-four" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=everyonePlayed&descending=true&limit=1' |
        field "json.load(sys.stdin)['Rows'][0]['Values']['everyonePlayed']")" "66"
check "while a series still counts only the account that watched every episode of it" \
    "$(api 'Inventory/Items?mediaType=Series' | named 'Harbour Lights' everyonePlayed)" "1"
NIGHT=$(api 'Inventory/Items?mediaType=Movie' | identify 'Night Signal (2023)')
BEFORE=$(api 'Inventory/Items?mediaType=Movie' | named 'Night Signal (2023)' everyonePlayCount)
curl -sf -X POST "$BASE/Users/$EXTRA/PlayedItems/$NIGHT" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '{}' >/dev/null ||
    refused "Users/$EXTRA/PlayedItems/$NIGHT"
check "a play by another account reaches the totals the caller had already read" \
    "$BEFORE/$(api 'Inventory/Items?mediaType=Movie' | named 'Night Signal (2023)' everyonePlayCount)" "0/1"

echo "== the page =="
# The page is half the plugin and nothing else ever runs it, so it is driven here against the
# answers this server just gave, with the web client's globals stubbed out.
mkdir -p "$WORK/page"
cp "$ROOT/Jellyfin.Plugin.Inventory/Configuration/configPage.html" "$ROOT/tests/page.mjs" \
    "$ROOT/tests/rows.json" "$WORK/page/"
curl -sf -X POST "$BASE/Inventory/Columns?level=Movie" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" \
    -H "$JSON" -d '["name","size","duration","sizePerHour","videoCodec","interlaced"]' >/dev/null || refused "Inventory/Columns?level=Movie"
# Two rows to a page, so the pager has something to count.
curl -sf -X POST "$BASE/Inventory/PageSize?size=2" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/PageSize?size=2"
api 'Inventory/Schema' >"$WORK/page/schema.json"
api 'Inventory/Items?mediaType=Movie&sortBy=size&descending=true&limit=100' >"$WORK/page/items.json"
api 'Inventory/Items?mediaType=Movie&search=Two%20Part' >"$WORK/page/one.json"
docker run --rm --init --security-opt label=disable --user "$(id -u):$(id -g)" -e HOME=/tmp \
    -e TZ=Asia/Tokyo -e "JSDOM=$JSDOM_VERSION" -v "$WORK/page:/w" -w /w "$NODE_IMAGE" sh -c \
    'set -e
     [ -f "node_modules/.jsdom-$JSDOM" ] || { rm -rf node_modules
         npm install --no-audit --no-fund --loglevel=error "jsdom@$JSDOM" \
           || { sleep 15; npm install --no-audit --no-fund --loglevel=error "jsdom@$JSDOM"; }
         touch "node_modules/.jsdom-$JSDOM"; }
     node /w/page.mjs /w/configPage.html /w/schema.json /w/items.json /w/one.json /w/rows.json' \
    >"$WORK/page/report.txt" 2>"$WORK/page/error.txt" ||
    {
        echo "the page did not render:"
        tail -5 "$WORK/page/error.txt"
    }
rendered() { sed -n "s/^$1=//p" "$WORK/page/report.txt"; }

check "the page turns its state into the query it sends" \
    "$(rendered query)" "Inventory/Items?mediaType=Movie&level=Movie&columnLevel=Movie&search=&filters=&sortBy=&descending=false&startIndex=0&limit=2&culture=en"
check "the page draws a row for every item" "$(rendered rows)" "7"
check "the title is the logo, worded like the rest of the page, and opens the repository beside the dashboard" \
    "$(rendered brand)" "https://github.com/ivenos/jellyfin_inventory|_blank|noopener noreferrer|Inventory"
check "the page links a row to the item it stands for" \
    "$(rendered link | cut -d= -f1)" "#/details?id"
check "the tab shows it is busy while the rows are on their way" \
    "$(rendered spinningWhileLoading)" "1"
check "and stops once they are drawn" "$(rendered spinningAfterwards)" "0"
check "and leaving while the rows are still coming does not strand it" \
    "$(rendered hide.stranded)" "0"
check "both export buttons are held while the file is being built" \
    "$(rendered export.during)" "true,true,1"
check "and handed back once it arrives, even if the table moved on meanwhile" \
    "$(rendered export.after)" "false,false,0"
check "an answer that arrives too late still takes the loading message down" \
    "$(rendered stale.overlay)" "0"
check "a table the user asked for does not discard the schema of the visit it was asked in" \
    "$(rendered stale.tabs)" "New Movies 7,New Series 3,New Music 3,New Books 2,New Audiobooks 5,New Photos 3"
check "and the answer to a visit that was left does not take down this visit's loading message" \
    "$(rendered overlay.pending)" "1"
check "which comes down when this visit is answered" \
    "$(rendered overlay.settled)/$(rendered overlay.tabs | cut -d, -f1)" "0/New Movies 7"
check "an export that never lands does not hold the buttons past the visit" \
    "$(rendered hung.during)/$(rendered hung.after)" "true,true/false,false"
check "and leaves no spinner behind on the way out" "$(rendered hung.spinning)" "0"
check "a first load that fails says so where the table would be" \
    "$(rendered failed.shown)/$(rendered failed.message)" "true/Could not load the inventory."
check "nor does a visit whose schema never arrived, which leaves no filter to open" \
    "$(rendered down.shown)/$(rendered down.message)" "true/Could not load the inventory."
check "and no button that would act on a table that never came" "$(rendered down.dead)" "true,true,true,true,true"
check "while a table drawn on an earlier visit stays, and stays filterable, when the server is gone on the way back" \
    "$(rendered offline.rows)/$(rendered offline.filters)" "7/false"
check "a page turn that fails does not skip the page behind it" \
    "$(rendered retry.asked)" "startIndex=2"
check "and leaves the pager on the page that is drawn" \
    "$(rendered retry.pager)/$(rendered retry.blank)" "1 / 4/false"
check "and a sort that fails does not turn the next page in an order that was never drawn" \
    "$(rendered retry.sorted)" "sortBy=&descending=false&startIndex=4"
check "and coming back to rows that did not arrive leaves the next page reachable" \
    "$(rendered retry.revisit)" "1"
check "a tab whose rows never arrive does not keep the rows of the one before it" \
    "$(rendered switch.selected)/$(rendered switch.rows)/$(rendered switch.headers)/$(rendered switch.totals)" \
    "Series 3/0/0/"
check "nor pages to turn through them" "$(rendered switch.pager)" "/true/true"
check "and the column picker is not offered over a table that is not there" \
    "$(rendered switch.columns)/$(rendered switch.boxes)/$(rendered failed.columns)" "true/0/true"
check "a header of the table on its way out does not sort the tab on its way in" "$(rendered early.sorts)" "-"
check "a right-to-left page keeps every value in its own reading order" \
    "$(rendered rtl.bare)/$(rendered rtl.name)/$(rendered rtl.totals)" "0/auto/3"
check "children that are thrown away close the control that asked for them" \
    "$(rendered stuck.opened)/$(rendered stuck.after)/$(rendered stuck.children)" "true/false/0"
check "a condition typed into the filter panel is sent in the unit the server keeps" \
    "$(rendered filter.sent)" '[{"column":"size","op":"ge","value":"1610612736"}]'
check "and lists the level the tab is expanded to, flat, with the columns of the tab" \
    "$(rendered filter.level)/$(rendered filter.before)/$(rendered filter.after)" "level=Child&columnLevel=Movie/7/0"
check "and the button counts the conditions that hold" "$(rendered filter.button)" "Filters (1)"
check "while one still waiting for its value asks for nothing" "$(rendered filter.idle)" "0"
check "an export asks for the level, the columns and the conditions the table is showing" \
    "$(rendered filter.exported)" "true,true,true"
check "an export of a tab opened to a level below its own writes that level" "$(rendered filter.opened)" "Child"
check "no more conditions can be added than the server takes" \
    "$(rendered filter.capped)/$(rendered filter.freed)" "true/false"
check "one that asks whether a cell is empty is sent without a value, and shows no box for one" \
    "$(rendered filter.bare)/$(rendered filter.valueless)" \
    '[{"column":"size","op":"ge","value":"1610612736"},{"column":"name","op":"empty"}]/0'
check "and the rows open again once the last condition is gone" "$(rendered filter.restored)" "7"
check "a page left behind the end of a library that shrank falls back to the last one there is" \
    "$(rendered beyond.asked)/$(rendered beyond.rows)/$(rendered beyond.pager)" "2,0/2/1 / 1"
check "a row opened in the tree draws its children right below it, and closing it takes them away" \
    "$(rendered tree.opened)/$(rendered tree.closed)" "0,1,1,0,0,0,0,0,0/child 1,child 2/0,0,0,0,0,0,0"
check "a second view of the page binds its own controls, not those of the view the web client kept" \
    "$(rendered twice.tabs)/$(rendered twice.schemas)/$(rendered twice.exports)" "6/1/1"
check "an export is saved under the name the server gives it" \
    "$(rendered export.saved)" "inventory-sent.csv"
check "coming back to the tab that was open keeps its sort and its page" \
    "$(rendered revisit.asked)" "sortBy=size&descending=true&startIndex=2"
check "a page turned while a changed condition is still waiting lists that condition from its first page" \
    "$(rendered debounce.asked)/$(rendered debounce.pager)" "startIndex=0/1 / 4"
check "a condition on a column the server no longer offers is dropped rather than breaking the page" \
    "$(rendered gone.asked)/$(rendered gone.button)/$(rendered gone.rows)" "1/Filters/7"
check "a value is sent in the unit the server keeps, a decimal comma is read as a point and digits grouped the way the table prints them as one number, which 23,976 frames and 0,125 GB are not" \
    "$(rendered units.sent)" "5400|128000|2147483648|1610612736|48000|23.976|134217728|none|none|2024-03-01|true|144p"
check "while one that cannot be read is marked and asks for nothing" \
    "$(rendered units.invalid)" "false|false|false|false|false|false|false|true|true|false|-|-"
check "a quality is picked from its classes, in their order, rather than typed" \
    "$(rendered units.classes)/$(rendered units.picked)" "144p,240p,360p,384p,404p,480p,540p,576p,720p,1080p,1440p,4K,8K/720p"
check "the table keeps its place when a column is ticked, and opens another page of rows at the top" \
    "$(rendered scroll.kept)/$(rendered scroll.turned)" "300/0"
check "a ticked column is stored behind the last chosen one the picker offers before it" \
    "$(rendered controls.ticked)" '["name","year","size","duration","sizePerHour","videoCodec","interlaced"]'
check "ctrl with an arrow key moves a column" \
    "$(rendered controls.moved)" '["size","name","duration","sizePerHour","videoCodec","interlaced"]'
check "a number column sorts largest first, a second click turns it round, and text sorts from the start" \
    "$(rendered controls.sorted)" "size=true,size=false,name=false"
check "a page size is stored, and the rows are asked for again from the first" \
    "$(rendered controls.size)" "Inventory/PageSize?size=250&culture=en/0,250"
check "a search is sent as it was typed" "$(rendered controls.search)" "Blue"
check "the page raises nothing while it is driven" "$(rendered raised)" "0"
check "a tab offers the columns that can have a value in it, in the picker and in the filters" \
    "$(rendered columns.movie)|$(rendered columns.movieFilter)|$(rendered columns.musicFilter)" \
    "duplicates,videoCodec,interlaced,height,audioCodec,subtitleTracks|duplicates,videoCodec,interlaced,height,audioCodec,subtitleTracks|artists,duplicates,audioCodec"
check "and still offers a column chosen before, so it can be taken off, even after a box was ticked while the tab loaded" \
    "$(rendered columns.music)" "artists,duplicates,audioCodec,subtitleTracks"
check "a filter taken to another tab keeps its column" \
    "$(rendered columns.carried)" "artists/artists,duplicates,videoCodec,interlaced,height,audioCodec,subtitleTracks"
check "the page takes its column headers from the strings" \
    "$(rendered headers)" "Name,Size,Duration,Size/hour,Video codec,Interlaced"
check "the page names every tab and how much it holds" \
    "$(rendered tabs)" "Movies 7,Series 3,Music 3,Books 2,Audiobooks 5,Photos 3"
check "the totals line counts the rows the server matched" \
    "$(rendered totals | cut -d' ' -f1-2)" "7 items"
check "the pager counts the pages the rows need" "$(rendered pager)" "1 / 4"
check "a single row is counted in the singular" \
    "$(rendered one.rows)/$(rendered one.totals | cut -d' ' -f1-2)" "1/1 item"

# Values chosen so every formatting rule has one case it alone can satisfy.
check "the page formats every kind of value the way it says it does" \
    "$(rendered exact.grid)" \
    "Exactly one gibibyte | 1.00 GB | 45 s | 3.73 GB | 128 kbit/s | 3/1/2024 | Yes | 1,234,567 | 2024 / One byte short of it | 1.00 GB | 1 h 0 min |  | 1.50 Mbit/s |  | No | 0 |  / Children that disagree | Mixed | Mixed | Mixed | Mixed | Mixed | Mixed | 2 | Mixed"
check "and adds the totals line up the same way" \
    "$(rendered exact.totals)" "3 items · 2.00 GB · 1 h 1 min"
check "and counts the pages those rows need" "$(rendered exact.pager)" "1 / 2"

curl -sf -X POST "$BASE/Inventory/PageSize?size=100" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/PageSize?size=100"

curl -sf -X POST "$BASE/Users/New" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '{"Name":"viewer","Password":"viewertest"}' >/dev/null || refused "Users/New"
VIEWER=$(curl -sf -X POST "$BASE/Users/AuthenticateByName" -H "$JSON" -H "$CLIENT" \
    -d '{"Username":"viewer","Pw":"viewertest"}' | field "json.load(sys.stdin)['AccessToken']")
# One [Authorize] on the class covers all nine routes, so a lost attribute shows on one of them.
for guarded in "Schema" "Items?mediaType=Movie" "Export?mediaType=Movie&format=csv" "Targets"; do
    check "reading ${guarded%%\?*} needs a token" \
        "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/$guarded")" "401"
    check "reading ${guarded%%\?*} needs an administrator" \
        "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/$guarded" \
            -H "Authorization: MediaBrowser Token=\"$VIEWER\"")" "403"
done
for guarded in "Columns?level=Movie" "PageSize?size=50" "Expand?mediaType=Series&level=Season" "Targets" "Targets/Held"; do
    check "posting ${guarded%%\?*} needs a token" \
        "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/$guarded" \
            -H "$JSON" -d '["name"]')" "401"
    check "posting ${guarded%%\?*} needs an administrator" \
        "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/$guarded" \
            -H "Authorization: MediaBrowser Token=\"$VIEWER\"" -H "$JSON" -d '["name"]')" "403"
done

check "a level that is not a level is rejected before it reaches the configuration file" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Columns?level=A%01B" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name"]')" "400"
check "a selection that names no known column is rejected" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/Columns?level=Movie" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["no-such-column"]')" "400"
check "a repeated column is stored once" \
    "$(curl -sf -X POST "$BASE/Inventory/Columns?level=Movie" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
        -d '["name","name","size","name"]' | field "','.join(json.load(sys.stdin)['Columns'])")" "name,size"
check "a level given in another case is stored the way the table asks for it" \
    "$(curl -sf -X POST "$BASE/Inventory/Columns?level=movie" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
        -d '["name","size"]' | field "json.load(sys.stdin)['Level']")" "Movie"

check "a filter reads the caller's playback though no column on screen does" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"played","op":"eq","value":true}]')" |
        field "(lambda d: '%s/%s' % (d['TotalCount'], ','.join(c['Key'] for c in d['Columns'])))(json.load(sys.stdin))")" "1/name,size"

check "and one on the totals reads every account's" \
    "$(api "Inventory/Items?mediaType=Movie&filters=$(filtered '[{"column":"everyonePlayCount","op":"ge","value":2}]')" |
        field "(lambda d: '%s/%s' % (d['TotalCount'], ','.join(c['Key'] for c in d['Columns'])))(json.load(sys.stdin))")" "1/name,size"
check "and so does a sort, which puts the one film played last" \
    "$(api 'Inventory/Items?mediaType=Movie&sortBy=played&limit=100' | field "json.load(sys.stdin)['Rows'][-1]['Id']")" "$MOVIE_ID"

check "a column level that is not a level is rejected rather than answered with the generic set" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Movie&columnLevel=Nonsense" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "and the export says the same" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Export?mediaType=Movie&format=csv&columnLevel=Nonsense" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "an empty column level falls back to the level being listed" \
    "$(curl -sf "$BASE/Inventory/Items?mediaType=Movie&columnLevel=&limit=1" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" |
        field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" "name,size"
check "unknown media type is rejected" \
    "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/Inventory/Items?mediaType=Nonsense" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "a page size the table would never ask for is rejected" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/PageSize?size=20000" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "and so is one below a single row" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/PageSize?size=0" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "400"
check "the largest page the table offers is taken" \
    "$(curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/Inventory/PageSize?size=10000" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"")" "200"
check "a page holds what was asked for" \
    "$(curl -sf -X POST "$BASE/Inventory/PageSize?size=3" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null &&
        api 'Inventory/Items?mediaType=Movie' | field "len(json.load(sys.stdin)['Rows'])")" "3"
check "the export is not cut off at the page size" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Movie&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
print(len(list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))) - 1)")" \
    "$(api 'Inventory/Items?mediaType=Movie' | field "json.load(sys.stdin)['TotalCount']")"
curl -sf -X POST "$BASE/Inventory/PageSize?size=1" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/PageSize?size=1"
check "expanding is not cut off at the page size either" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&parentIds=$SEASON_ID" |
        field "len(json.load(sys.stdin)['Rows'])")" "3"
curl -sf -X POST "$BASE/Inventory/PageSize?size=3" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/PageSize?size=3"

# The rows are dropped by a library event, not by a clock, and only the movie tab is covered below.
curl -sf "$BASE/Items/$ALBUM_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -o "$WORK/album.json" || refused "Items/$ALBUM_ID" GET
python3 -c "
import json
item = json.load(open('$WORK/album.json'))
item['Name'] = '@Renamed;=1+1'
json.dump(item, open('$WORK/album-renamed.json', 'w'))"
curl -sf -X POST "$BASE/Items/$ALBUM_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d @"$WORK/album-renamed.json" >/dev/null || refused "Items/$ALBUM_ID"
i=0
until [ "$(api 'Inventory/Items?mediaType=MusicAlbum' | named '@Renamed;=1+1' name)" = "@Renamed;=1+1" ] ||
    [ "$i" -gt 10 ]; do
    i=$((i + 1))
    sleep 1
done
check "a rename outside the movie tab reaches the table as well" \
    "$(api 'Inventory/Items?mediaType=MusicAlbum' | named '@Renamed;=1+1' name)" "@Renamed;=1+1"
check "a name that holds another separator stays one cell, so a spreadsheet splitting there finds no formula" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=MusicAlbum&format=csv" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, re, sys
text = sys.stdin.buffer.read().decode('utf-8-sig')
kept = [r[0] for r in csv.reader(io.StringIO(text))]
split = [c for r in csv.reader(io.StringIO(text), delimiter=';') for c in r
         if c[:1] in ('=', '+', '-', '@') and not re.fullmatch(r'-?[\d.,]+', c)]
print('ok' if \"'@Renamed;=1+1\" in kept and not split else (kept, split))")" "ok"
curl -sf -X POST "$BASE/Items/$ALBUM_ID" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d @"$WORK/album.json" >/dev/null || refused "Items/$ALBUM_ID"

echo "== a growing library =="
cp -R "$WORK/media/movies/Blue Harbour (2021)" "$WORK/media/movies/Late Arrival 2 (2025)"
mv "$WORK/media/movies/Late Arrival 2 (2025)/Blue Harbour (2021).mkv" \
    "$WORK/media/movies/Late Arrival 2 (2025)/Late Arrival 2 (2025).mkv"
cp -R "$WORK/media/spare/Late Arrival 10 (2025)" "$WORK/media/spare/Late Arrival 11 (2025)" "$WORK/media/spare/Disc Rip (2001)" "$WORK/media/movies/"
mkdir -p "$WORK/media/movies/Late Cut (2025)"
cp "$WORK/media/movies/Blue Harbour (2021)/Blue Harbour (2021).mkv" "$WORK/media/movies/Late Cut (2025)/Late Cut (2025) - 1080p.mkv"
cp "$WORK/media/movies/Double Cut (2022)/Double Cut (2022).mkv" "$WORK/media/movies/Late Cut (2025)/Late Cut (2025) - 360p.mkv"
mkdir -p "$WORK/media/movies/Late Stream (2025)"
printf 'http://127.0.0.1:9/late-stream.mkv\n' >"$WORK/media/movies/Late Stream (2025)/Late Stream (2025).strm"
curl -sf -X POST "$BASE/Inventory/Columns?level=Video" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","container","size","duration","sizePerHour","videoCodec"]' >/dev/null || refused "Inventory/Columns?level=Video"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
printf 'waiting for the new films'
i=0
until [ "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video&limit=100' |
    field "(lambda d: '%s/%s' % (d['TotalCount'], [bool(r['Values']['videoCodec']) for r in d['Rows'] if r['Values']['name'] in ('Disc Rip (2001)', 'Late Arrival 10 (2025)', 'Late Arrival 11 (2025)', 'Late Cut (2025)')]))(json.load(sys.stdin))")" = "13/[True, True, True, True]" ]; do
    i=$((i + 1))
    [ "$i" -gt 40 ] && {
        echo
        echo "the new films never arrived" >&2
        exit 1
    }
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    printf '.'
    sleep 3
done
echo
check "a film added while the server runs reaches the table without a restart" \
    "$(api 'Inventory/Items?mediaType=Movie' | field "json.load(sys.stdin)['TotalCount']")" "13"
check "a .strm, whose file is only an address, weighs nothing" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video&search=Late%20Stream' | named 'Late Stream (2025)' size)" "None"
LATE_CUT=$(api 'Inventory/Items?mediaType=Movie&search=Late%20Cut&limit=1000' | identify 'Late Cut (2025)')
check "two cuts of which neither goes by the name of their folder are both named after what their file adds" \
    "$(api "Inventory/Items?mediaType=Movie&level=Version&parentIds=$LATE_CUT" | field "'|'.join(sorted(r['Values']['name'] for r in json.load(sys.stdin)['Rows']))")" \
    "Late Cut (2025) - 1080p|Late Cut (2025) - 360p"
edit "$LATE_CUT" '{"Name": "Renamed Cut", "LockedFields": ["Name"]}'
i=0
until [ "$(api 'Inventory/Items?mediaType=Movie&search=Renamed%20Cut' | field "json.load(sys.stdin)['TotalCount']")" = 3 ] || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
check "a search that only the names of the cuts meet counts both, though the one played by default goes by the film's id" \
    "$(api "Inventory/Items?mediaType=Movie&search=$(filtered 'Renamed Cut -')" | field "(lambda d: '%s/%s' % (d['TotalCount'], d['TotalSize']))(json.load(sys.stdin))")" \
    "2/$(cat "$WORK/media/movies/Late Cut (2025)"/*.mkv | wc -c | tr -d ' ')"
check "a container is the one name the file goes by, out of the six ffprobe has for an mp4" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video&search=Late%20Arrival' | named 'Late Arrival 10 (2025)' container)" "mp4"
check "and an m4v keeps its own name, which is not among them" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video&search=Late%20Arrival' | named 'Late Arrival 11 (2025)' container)" "m4v"
check "names sort by the number in them, so 2 comes ahead of 10" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Late%20Arrival&sortBy=name' |
        field "','.join(r['Values']['name'] for r in json.load(sys.stdin)['Rows'])")" \
    "Late Arrival 2 (2025),Late Arrival 10 (2025),Late Arrival 11 (2025)"
check "a disc folder weighs every file of the disc, not the one jellyfin probed nor the extras beside it, and takes no rate from a runtime that is not theirs" \
    "$(api 'Inventory/Items?mediaType=Movie&columnLevel=Video&search=Disc%20Rip' |
        field "(lambda v: '%s/%s/%s' % (v['size'], v['duration'] is not None, v['sizePerHour']))(json.load(sys.stdin)['Rows'][0]['Values'])")" \
    "$(find "$WORK/media/movies/Disc Rip (2001)/VIDEO_TS" -type f -exec cat {} + | wc -c | tr -d ' ')/True/None"
rm -rf "$WORK/media/movies/Late Arrival 2 (2025)" "$WORK/media/movies/Late Arrival 10 (2025)" \
    "$WORK/media/movies/Late Arrival 11 (2025)" "$WORK/media/movies/Disc Rip (2001)" "$WORK/media/movies/Late Cut (2025)" \
    "$WORK/media/movies/Late Stream (2025)"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
i=0
until [ "$(api 'Inventory/Items?mediaType=Movie' | field "json.load(sys.stdin)['TotalCount']")" = "7" ] || [ "$i" -gt 40 ]; do
    i=$((i + 1))
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    sleep 3
done
check "and one taken away leaves it again" \
    "$(api 'Inventory/Items?mediaType=Movie' | field "json.load(sys.stdin)['TotalCount']")" "7"

mkdir -p "$WORK/media/copies/Night Signal (2023)"
# A scan by 12.0 drops the id an edit gave the copy once it is merged, but not one its folder holds.
printf '<movie><tmdbid>1003</tmdbid></movie>\n' >"$WORK/media/copies/Night Signal (2023)/movie.nfo"
cp "$WORK/media/movies/Night Signal (2023)/Night Signal (2023).mkv" "$WORK/media/copies/Night Signal (2023)/Night Signal (2023) - 4K.mkv"
settled
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Copies&collectionType=movies&paths=/media/copies&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Copies"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
i=0
until [ "$(api 'Inventory/Items?mediaType=Movie&search=Night%20Signal' | field "json.load(sys.stdin)['TotalCount']")" = "2" ] || [ "$i" -gt 40 ]; do
    i=$((i + 1))
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    sleep 3
done
curl -sf -X POST "$BASE/Inventory/Columns?level=MusicVideo" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","duplicates"]' >/dev/null || refused "Inventory/Columns?level=MusicVideo"
for night in $(api 'Inventory/Items?mediaType=Movie&search=Night%20Signal' | field "' '.join(r['Id'] for r in json.load(sys.stdin)['Rows'])"); do
    edit "$night" '{"ProviderIds": {"Tmdb": "1003"}}'
done
nights() { twins Movie | python3 -c "import sys; print(','.join(p for p in sys.stdin.read().strip().split(',') if p.startswith('Night')))"; }
i=0
until [ "$(nights)" = "Night Signal (2023)=1,Night Signal (2023)=1" ] || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
check "the same film in a second library is a duplicate of the first" "$(nights)" "Night Signal (2023)=1,Night Signal (2023)=1"
curl -sf -X POST "$BASE/Videos/MergeVersions?ids=$(api 'Inventory/Items?mediaType=Movie&search=Night%20Signal' |
    field "','.join(r['Id'] for r in json.load(sys.stdin)['Rows'])")" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Videos/MergeVersions"
TWICE=$(($(wc -c <"$WORK/media/movies/Night Signal (2023)/Night Signal (2023).mkv") * 2))
i=0
until [ "$(api 'Inventory/Items?mediaType=Movie&search=Night%20Signal' | field "json.load(sys.stdin)['TotalSize']")" = "$TWICE" ] || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
# 12.0 hides the version in the other library, while 12.1 lists it there as a row of its own.
check "a film grouped with a version in another library weighs both files once, whether or not that library lists it" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Night%20Signal' | field "json.load(sys.stdin)['TotalSize']")" "$TWICE"
check "and is no longer a duplicate of it" "$(nights | tr ',' '\n' | sort -u)" "Night Signal (2023)=0"
edit "$TWO_CUTS" '{"ProviderIds": {"Tmdb": "1003"}}'
i=0
until twins Movie | grep -q 'Two Cuts (2019)=[1-9]' || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
check "a third film with that id counts the two grouped ones as one" \
    "$(twins Movie | tr ',' '\n' | grep -e '^Night' -e '^Two Cuts' | sort -u | tr '\n' ' ')" "Night Signal (2023)=1 Two Cuts (2019)=1 "
edit "$TWO_CUTS" '{"ProviderIds": {}}'

echo "== a show kept twice, and an episode in two files =="
cp -R "$WORK/media/shows/Long Run (2020)" "$WORK/media/shows/Long Run Again (2020)"
mkdir -p "$WORK/media/shows/Twin Cut (2024)/Season 01"
cp "$WORK/media/shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E01.mkv" "$WORK/media/shows/Twin Cut (2024)/Season 01/Twin Cut S01E01.mkv"
cp "$WORK/media/shows/Long Run (2020)/Season 01/Long Run S01E01.mkv" "$WORK/media/shows/Twin Cut (2024)/Season 01/Twin Cut S01E01 - Season 1 Remux.mkv"
curl -sf -X POST "$BASE/Inventory/Columns?level=Video" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","series","children","duplicates","size","resolution","quality","videoCodec"]' >/dev/null || refused "Inventory/Columns?level=Video"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
printf 'waiting for the new shows'
i=0
until [ "$(api 'Inventory/Items?mediaType=Series&columnLevel=Video&limit=1000' |
    field "(lambda d: '%s/%s' % (d['TotalCount'], [r['Values']['children'] for r in d['Rows'] if r['Values']['name'] in ('Long Run Again', 'Twin Cut')]))(json.load(sys.stdin))")" = "5/[2, 1]" ] &&
    [ "$(api 'Inventory/Items?mediaType=Series&level=Version&columnLevel=Video&search=Twin&limit=1000' | field "len([r for r in json.load(sys.stdin)['Rows'] if r['Values']['videoCodec']])")" = 2 ]; do
    i=$((i + 1))
    [ "$i" -gt 40 ] && {
        echo
        echo "the new shows never arrived" >&2
        exit 1
    }
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    printf '.'
    sleep 3
done
echo
check "a tab of shows with an episode in two files has a level for the files" \
    "$(api 'Inventory/Schema' | field "','.join(l['Level'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Series' for l in t['Levels'])")" \
    "Series,Season,Episode,Version"
TWIN=$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=Video&limit=1000' | field "[r for r in json.load(sys.stdin)['Rows'] if r['Values']['name'] == 'Twin Cut S01E01'][0]['Id']")
check "the episode opens to its files and holds the resolution they differ in mixed, and so do its season and its show, which hold nothing else" \
    "$(api 'Inventory/Items?mediaType=Series&search=Twin&columnLevel=Video&limit=1000' |
        field "'|'.join('%s:%s' % (r['Values']['name'], r['Values']['resolution']) for r in json.load(sys.stdin)['Rows'] if r['Expandable'])")" \
    "Season 1:Mixed|Twin Cut:Mixed|Twin Cut S01E01:Mixed"
check "and the lowest quality of its files with a plus, which its season and its show take on" \
    "$(api 'Inventory/Items?mediaType=Series&search=Twin&columnLevel=Video&limit=1000' |
        field "'|'.join('%s:%s' % (r['Values']['name'], r['Values']['quality']) for r in json.load(sys.stdin)['Rows'] if r['Expandable'])")" \
    "Season 1:360p+|Twin Cut:360p+|Twin Cut S01E01:360p+"
check "a season and a show take on the size per hour and the bitrate an episode holds mixed" \
    "$(api "Inventory/Items?mediaType=Series&search=Twin&filters=$(filtered '[{"column":"sizePerHour","op":"empty"}]')" | field "json.load(sys.stdin)['TotalCount']")/$(api \
        "Inventory/Items?mediaType=Series&search=Twin&filters=$(filtered '[{"column":"totalBitrate","op":"empty"}]')" | field "json.load(sys.stdin)['TotalCount']")" "0/0"
check "its files are named after it and what their names add, and weigh what the show does" \
    "$(api "Inventory/Items?mediaType=Series&level=Version&parentIds=$TWIN&columnLevel=Video" | field "(lambda d: '%s/%s' % ('|'.join(r['Values']['name'] for r in d['Rows']), sum(r['Values']['size'] for r in d['Rows'])))(json.load(sys.stdin))")" \
    "Twin Cut S01E01|Twin Cut S01E01 - Season 1 Remux/$(cat "$WORK/media/shows/Twin Cut (2024)/Season 01"/*.mkv | wc -c | tr -d ' ')"
check "and the files of the tab are every episode once, the one in two files twice" \
    "$(api 'Inventory/Items?mediaType=Series&level=Version' | field "(lambda d: '%s/%s' % (d['TotalCount'], d['TotalSize']))(json.load(sys.stdin))")" \
    "$(api 'Inventory/Items?mediaType=Series&level=Episode' | field "(lambda d: '%s/%s' % (d['TotalCount'] + 1, d['TotalSize']))(json.load(sys.stdin))")"
check "a search that finds a season and one of its files counts the file once" \
    "$(api 'Inventory/Items?mediaType=Series&search=Season%201' | field "json.load(sys.stdin)['TotalSize']")" \
    "$(api 'Inventory/Items?mediaType=Series&level=Season&search=Season%201' | field "json.load(sys.stdin)['TotalSize']")"
settled
check "and a film grouped with its copy in another library stays one title after the next scan" \
    "$(nights | tr ',' '\n' | sort -u)" "Night Signal (2023)=0"
seasons() {
    api "Inventory/Items?mediaType=Series&level=$1&columnLevel=Video&limit=1000" |
        field "','.join(sorted('%s %s=%s' % (r['Values']['series'] or '', r['Values']['name'], r['Values']['duplicates']) for r in json.load(sys.stdin)['Rows']))"
}
check "a show kept twice without an id counts no duplicate, while its episodes are still held against the others of the same show" \
    "$(twins Series)|$(seasons Episode | tr ',' '\n' | cut -d= -f2 | sort -u)" "Harbour Lights=None,Long Run=None,Long Run Again=None,Patchy=None,Twin Cut=None|0"
for show in "Long Run" "Long Run Again"; do
    edit "$(api 'Inventory/Items?mediaType=Series&limit=1000' | identify "$show")" '{"ProviderIds": {"Tvdb": "2001"}}'
done
i=0
until twins Series | grep -q 'Long Run Again=1' || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
check "a show a provider gave one id twice is a duplicate, and so is each of its seasons and episodes" \
    "$(twins Series)|$(seasons Season)|$(seasons Episode)" \
    "Harbour Lights=None,Long Run=1,Long Run Again=1,Patchy=None,Twin Cut=None|Harbour Lights Season 1=0,Long Run Again Season 1=1,Long Run Again Season 2=1,Long Run Season 1=1,Long Run Season 2=1,Patchy Season 1=0,Twin Cut Season 1=0|Harbour Lights Harbour Lights S01E01=0,Harbour Lights Harbour Lights S01E02=0,Harbour Lights Harbour Lights S01E03=0,Long Run Again Long Run S01E01=1,Long Run Again Long Run S02E01=1,Long Run Long Run S01E01=1,Long Run Long Run S02E01=1,Patchy Patchy S01E05=0,Patchy Patchy S01E06=0,Twin Cut Twin Cut S01E01=0"
rm -rf "$WORK/media/shows/Long Run Again (2020)" "$WORK/media/shows/Twin Cut (2024)"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
i=0
until [ "$(api 'Inventory/Items?mediaType=Series' | field "json.load(sys.stdin)['TotalCount']")" = "3" ] || [ "$i" -gt 40 ]; do
    i=$((i + 1))
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    sleep 3
done
check "and the shows taken away leave the tab without the level for files" \
    "$(api 'Inventory/Schema' | field "','.join(l['Level'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Series' for l in t['Levels'])")" \
    "Series,Season,Episode"

echo "== an interlaced episode, dolby vision and a day-long one =="
mkdir -p "$WORK/media/shows/Field Order (2021)/Season 01" "$WORK/media/shows/Overnight Feed (2021)/Season 01"
cp "$WORK/media/shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E01.mkv" "$WORK/media/shows/Field Order (2021)/Season 01/Field Order S01E01.mkv"
cp "$WORK/media/spare/Field Order S01E02.mkv" "$WORK/media/spare/Field Order S01E03.mp4" "$WORK/media/spare/Field Order S01E04.mp4" \
    "$WORK/media/spare/Field Order S01E05.mp4" "$WORK/media/shows/Field Order (2021)/Season 01/"
cp "$WORK/media/spare/Overnight Feed S01E01.mkv" "$WORK/media/shows/Overnight Feed (2021)/Season 01/"
curl -sf -X POST "$BASE/Inventory/Columns?level=Video" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","quality","videoRange","duration"]' >/dev/null || refused "Inventory/Columns?level=Video"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
printf 'waiting for the new shows'
i=0
until [ "$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=Video&limit=1000' |
    field "len([r for r in json.load(sys.stdin)['Rows'] if r['Values']['name'].startswith(('Field Order', 'Overnight Feed')) and r['Values']['quality']])")" = 6 ]; do
    i=$((i + 1))
    [ "$i" -gt 40 ] && {
        echo
        echo "the new shows never arrived" >&2
        exit 1
    }
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    printf '.'
    sleep 3
done
echo
FIELD=$(api 'Inventory/Items?mediaType=Series&limit=1000' | identify 'Field Order')
check "an interlaced episode is in an interlaced class, which its season and its show take as the lowest over a progressive one as high" \
    "$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=Video&limit=1000' |
        field "'|'.join(sorted('%s:%s' % (r['Values']['name'], r['Values']['quality']) for r in json.load(sys.stdin)['Rows'] if r['Values']['name'].startswith('Field Order')))")|$(api \
            "Inventory/Items?mediaType=Series&level=Season&parentIds=$FIELD&columnLevel=Video" | named 'Season 1' quality)|$(api \
            'Inventory/Items?mediaType=Series&columnLevel=Video&limit=1000' | named 'Field Order' quality)" \
    "Field Order S01E01:1080p|Field Order S01E02:1080i|Field Order S01E03:1080p|Field Order S01E04:1080p|Field Order S01E05:1080p|1080i+|1080i+"
DOLBY=$(filtered '[{"column":"videoRange","op":"contains","value":"dolby vision"}]')
check "a range is named the way people know it, and a filter and an export take that name" \
    "$(api "Inventory/Items?mediaType=Series&level=Episode&columnLevel=Video&filters=$DOLBY" |
        field "'|'.join('%s:%s' % (r['Values']['name'], r['Values']['videoRange']) for r in json.load(sys.stdin)['Rows'])")|$(curl -sf \
            "$BASE/Inventory/Export?mediaType=Series&level=Episode&columnLevel=Video&format=csv&filters=$DOLBY" \
            -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
print('|'.join(r[rows[0].index('HDR')] for r in rows[1:]))")" \
    "Field Order S01E03:Dolby Vision (HDR10)|Field Order S01E04:Dolby Vision (HLG)|Field Order S01E05:Dolby Vision|Dolby Vision (HDR10)|Dolby Vision (HLG)|Dolby Vision"
curl -sf "$BASE/Inventory/Export?mediaType=Series&columnLevel=Video&format=ods&search=Overnight" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -o "$WORK/overnight.ods" || refused "Inventory/Export?search=Overnight&format=ods" GET
check "a runtime past a day is written in the ods in hours past 24" \
    "$(python3 -c "
import re, zipfile
content = zipfile.ZipFile('$WORK/overnight.ods').read('content.xml').decode()
print(' '.join(sorted({h + 'h=' + clock for h, clock in re.findall(r'office:time-value=\"PT(\d+)H[^\"]*\"><text:p>([^<]*)</text:p>', content)})))")" \
    "25h=25:00:00"
rm -rf "$WORK/media/shows/Field Order (2021)" "$WORK/media/shows/Overnight Feed (2021)"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
i=0
until [ "$(api 'Inventory/Items?mediaType=Series' | field "json.load(sys.stdin)['TotalCount']")" = "3" ] || [ "$i" -gt 40 ]; do
    i=$((i + 1))
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    sleep 3
done

echo "== one language in several spellings =="
mkdir -p "$WORK/media/shows/Spelled Out (2021)/Season 01"
cp "$WORK/media/spare/Spelled Out S01E0"?.mkv "$WORK/media/shows/Spelled Out (2021)/Season 01/"
curl -sf -X POST "$BASE/Inventory/Columns?level=Video" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","audioLanguages","subtitleLanguages"]' >/dev/null || refused "Inventory/Columns?level=Video"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
printf 'waiting for the new show'
i=0
until [ "$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=Video&search=Spelled%20Out&limit=10' |
    field "len([r for r in json.load(sys.stdin)['Rows'] if r['Values']['subtitleLanguages']])")" = 5 ]; do
    i=$((i + 1))
    [ "$i" -gt 40 ] && {
        echo
        echo "the new show never arrived" >&2
        exit 1
    }
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    printf '.'
    sleep 3
done
echo
spoken() {
    api "Inventory/Items?mediaType=Series&level=Episode&search=Spelled%20Out&filters=$(filtered "[{\"column\":\"$1\",\"op\":\"$2\",\"value\":\"$3\"}]")" |
        field "json.load(sys.stdin)['TotalCount']"
}
check "a language is listed by the code jellyfin keeps for it however a track spells it, and one jellyfin has no code for as it is spelled" \
    "$(api 'Inventory/Items?mediaType=Series&level=Episode&columnLevel=Video&search=Spelled%20Out&limit=10' |
        field "'|'.join(sorted('%s:%s/%s' % (r['Values']['name'], r['Values']['audioLanguages'], r['Values']['subtitleLanguages']) for r in json.load(sys.stdin)['Rows']))")" \
    "Spelled Out S01E01:deu, eng/deu, Elvish, pt-br, spa|Spelled Out S01E02:deu, eng/deu, Elvish, pt-br, spa|Spelled Out S01E03:deu, eng/deu, Elvish, pt-br, spa|Spelled Out S01E04:deu, eng/deu, Elvish, pt-br, spa|Spelled Out S01E05:deu, eng/deu, Elvish, pt-br, spa"
check "so a show whose episodes spell a language differently is not mixed in it" \
    "$(api 'Inventory/Items?mediaType=Series&columnLevel=Video&search=Spelled%20Out' |
        field "[('%s/%s' % (r['Values']['audioLanguages'], r['Values']['subtitleLanguages'])) for r in json.load(sys.stdin)['Rows'] if r['Values']['name'] == 'Spelled Out'][0]")" \
    "deu, eng/deu, Elvish, pt-br, spa"
check "a filter finds a language by any of its spellings, and one jellyfin has no code for as it is spelled" \
    "$(spoken audioLanguages eq German)/$(spoken audioLanguages eq de)/$(spoken subtitleLanguages eq ger)/$(spoken subtitleLanguages ne GERMAN)/$(spoken subtitleLanguages eq elvish)" \
    "5/5/5/0/5"
check "a filter takes a regional tag, a native name or a name jellyfin lists only beside another, but keeps a variant jellyfin lists apart" \
    "$(spoken audioLanguages eq de-AT)/$(spoken audioLanguages eq deutsch)/$(spoken subtitleLanguages eq ESPAÑOL)/$(spoken subtitleLanguages eq Spanish)/$(spoken subtitleLanguages eq pt-BR)/$(spoken subtitleLanguages eq Portuguese)" \
    "5/5/5/5/5/0"
check "and an export writes the code" \
    "$(curl -sf "$BASE/Inventory/Export?mediaType=Series&columnLevel=Video&format=csv&search=Spelled%20Out" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" | python3 -c "
import csv, io, sys
rows = list(csv.reader(io.StringIO(sys.stdin.buffer.read().decode('utf-8-sig'))))
print('|'.join('%s:%s' % (r[0], r[rows[0].index('Audio languages')]) for r in rows[1:]))")" \
    "Spelled Out:deu, eng"
rm -rf "$WORK/media/shows/Spelled Out (2021)"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
i=0
until [ "$(api 'Inventory/Items?mediaType=Series' | field "json.load(sys.stdin)['TotalCount']")" = "3" ] || [ "$i" -gt 40 ]; do
    i=$((i + 1))
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    sleep 3
done

mkdir -p "$WORK/media/musicvideos/Signal Song"
cp "$WORK/media/shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E01.mkv" "$WORK/media/musicvideos/Signal Song/Signal Song - 1080p.mkv"
cp "$WORK/media/movies/Double Cut (2022)/Double Cut (2022).mkv" "$WORK/media/musicvideos/Signal Song/Signal Song - 360p.mkv"
cp "$WORK/media/movies/Double Cut (2022)/Double Cut (2022).mkv" "$WORK/media/musicvideos/Echo Song.mkv"
for clip in "Signal Song/Signal Song - 1080p" "Signal Song/Signal Song - 360p" "Echo Song"; do
    printf '<musicvideo><artist>Test Band</artist><imdbid>tt0000777</imdbid></musicvideo>\n' >"$WORK/media/musicvideos/$clip.nfo"
done
cp "$WORK/media/shows/Harbour Lights (2022)/Season 01/Harbour Lights S01E01.mkv" "$WORK/media/photos/Harbour Walk.mkv"
cp "$WORK/media/movies/Double Cut (2022)/Double Cut (2022).mkv" "$WORK/media/photos/Quay Walk.mkv"
mkdir -p "$WORK/media/movies/Radio Play (2003)"
cp "$WORK/media/spare/Radio Play (2003).mkv" "$WORK/media/movies/Radio Play (2003)/"
printf '1\n00:00:00,000 --> 00:00:02,000\nHello\n\n' >"$WORK/media/movies/Radio Play (2003)/Radio Play (2003).en.srt"
settled
curl -sf --max-time 600 -X POST "$BASE/Library/VirtualFolders?name=Music%20videos&collectionType=musicvideos&paths=/media/musicvideos&refreshLibrary=false" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d "$OFFLINE" >/dev/null || refused "Library/VirtualFolders?name=Music videos"
curl -sf -X POST "$BASE/Library/Refresh" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Library/Refresh"
curl -sf -X POST "$BASE/Inventory/Columns?level=Photo" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '["name","videoCodec","audioCodec"]' >/dev/null || refused "Inventory/Columns?level=Photo"
probed() { api "Inventory/Items?mediaType=$1&columnLevel=Photo&limit=1000${3:-}" | field "len([r for r in json.load(sys.stdin)['Rows'] if r['Values'].get('$2')])"; }
i=0
until [ "$(probed MusicVideo videoCodec '&level=Version')/$(probed Video videoCodec)/$(probed Movie audioCodec '&search=Radio%20Play')" = "3/2/1" ] ||
    [ "$i" -gt 40 ]; do
    i=$((i + 1))
    [ $((i % 10)) = 0 ] && curl -sf -X POST "$BASE/Library/Refresh" \
        -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1 || true
    sleep 3
done
for walk in "Harbour Walk" "Quay Walk"; do
    edit "$(api 'Inventory/Items?mediaType=Video&columnLevel=MusicVideo&limit=1000' | identify "$walk")" '{"ProviderIds": {"Imdb": "tt0000888"}}'
done
i=0
until [ "$(twins Video)" = "Harbour Walk=1,Quay Walk=1" ] || [ "$i" -gt 15 ]; do
    i=$((i + 1))
    sleep 1
done
OFFERS=$(api 'Inventory/Schema' | field "json.dumps({c['Key']: c['MediaTypes'] for c in json.load(sys.stdin)['Columns']})")
EVERY=$(api 'Inventory/Schema' | field "json.dumps([c['Key'] for c in json.load(sys.stdin)['Columns']])")
SEEN=$(api 'Inventory/Schema' | field "'\n'.join(t['MediaType'] + ' ' + l['Level'] for t in json.load(sys.stdin)['MediaTypes'] for l in t['Levels'])" |
    while read -r type level; do
        curl -sf -X POST "$BASE/Inventory/Columns?level=$level" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
            -d "$EVERY" >/dev/null || refused "Inventory/Columns?level=$level"
        printf '%s ' "$type"
        api "Inventory/Items?mediaType=$type&level=$level&limit=10000" |
            field "' '.join(sorted({'$level.' + k for r in json.load(sys.stdin)['Rows'] for k, v in r['Values'].items() if v is not None and '$type' not in ${OFFERS}[k]})) or '-'"
    done)
check "no column has a value in a tab that does not offer it" \
    "$(printf '%s\n' "$SEEN" | cut -d' ' -f1 | uniq | paste -sd, -)/$(printf '%s\n' "$SEEN" | grep -v ' -$' | cut -d' ' -f2- | paste -sd' ' - | sed 's/^$/none/')" \
    "Movie,Series,MusicAlbum,MusicVideo,Video,Book,AudioBook,Photo/none"
check "a version a search finds names no item, since it is named after its own" \
    "$(api 'Inventory/Items?mediaType=MusicVideo&search=Signal&limit=1000' |
        field "','.join(sorted('%s=%s' % (r['Values']['name'], r.get('Within')) for r in json.load(sys.stdin)['Rows']))")" \
    "Signal Song - 1080p=None,Signal Song - 1080p=None,Signal Song - 360p=None"
check "a film without a picture still counts its subtitles" \
    "$(api 'Inventory/Items?mediaType=Movie&search=Radio%20Play' | field "(lambda v: '%s/%s' % (v['subtitleTracks'], v['subtitleLanguages']))(json.load(sys.stdin)['Rows'][0]['Values'])")" "1/eng"

curl -sf -X POST "$BASE/Plugins/$GUID/Configuration" -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" \
    -d '{"Presets":null,"Expanded":null,"PageSize":100}' >/dev/null || refused "Plugins/$GUID/Configuration"
check "a configuration stored with empty lists through jellyfin's own endpoint still answers everywhere" \
    "$(for route in Schema 'Items?mediaType=Series' 'Export?mediaType=Series&format=csv'; do
        curl -s -o /dev/null -w '%{http_code} ' "$BASE/Inventory/$route" -H "Authorization: MediaBrowser Token=\"$TOKEN\""
    done)" "200 200 200 "

echo "== restart =="
curl -sf -X POST "$BASE/Inventory/Columns?level=Book" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" -H "$JSON" -d '["name","container"]' >/dev/null || refused "Inventory/Columns?level=Book"
curl -sf -X POST "$BASE/Inventory/Expand?mediaType=Series&level=Season" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/Expand?mediaType=Series&level=Season"
curl -sf -X POST "$BASE/Inventory/PageSize?size=250" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null || refused "Inventory/PageSize?size=250"
docker restart "$CONTAINER" >/dev/null
i=0
until curl -sf --max-time 10 "$BASE/Inventory/Schema" \
    -H "Authorization: MediaBrowser Token=\"$TOKEN\"" >/dev/null 2>&1; do
    i=$((i + 1))
    [ "$i" -gt 90 ] && {
        echo "server did not come back" >&2
        exit 1
    }
    sleep 2
done
check "a stored column selection survives a restart" \
    "$(api 'Inventory/Items?mediaType=Book&limit=1' | field "','.join(c['Key'] for c in json.load(sys.stdin)['Columns'])")" "name,container"
check "so does how far a tab is expanded" \
    "$(api 'Inventory/Schema' | field "[t['ExpandedTo'] for t in json.load(sys.stdin)['MediaTypes'] if t['MediaType']=='Series'][0]")" "Season"
check "and the page size the table starts with" \
    "$(api 'Inventory/Schema' | field "json.load(sys.stdin)['PageSize']")" "250"

echo
if [ "$FAIL" != 0 ]; then
    echo "the last lines from $IMAGE, since a check that reads nothing says nothing:"
    docker logs --tail 30 "$CONTAINER" 2>&1 | sed 's/^/    /'
    echo
fi
REACHED_END=1
echo "$PASS passed, $FAIL failed"
[ "$FAIL" = 0 ]
