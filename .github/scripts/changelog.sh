#!/bin/sh
# Checks the format of CHANGELOG.md, adds dependency updates, turns Unreleased into a release and prints release notes.
set -eu

FILE="${CHANGELOG:-CHANGELOG.md}"

die() {
    if [ -n "${GITHUB_ACTIONS:-}" ]; then echo "::error::$*" >&2; else echo "changelog: $*" >&2; fi
    exit 1
}

rewrite() {
    awk "$@" "$FILE" >"$FILE.tmp" || {
        status=$?
        rm -f "$FILE.tmp"
        return "$status"
    }
    mv "$FILE.tmp" "$FILE"
}

dependency() {
    [ -n "$1" ] && [ -n "$2" ] && [ -n "$3" ] || die "a dependency needs a name, the old and the new version"
    [ -f "$FILE" ] || die "there is no $FILE"
    if ! grep -q '^## \[[0-9]' "$FILE"; then
        echo "changelog: nothing is released yet, so $1 gets no line" >&2
        return 0
    fi
    export NAME="$1" FROM="$2" TO="$3"
    # shellcheck disable=SC2016
    rewrite '
        { line[NR] = $0 }
        END {
            for (i = 1; i <= NR; i++) {
                if (line[i] ~ /^## \[Unreleased\]/) start = i
                else if (start && !stop && line[i] ~ /^(## \[|\[[^]]+\]: )/) stop = i
            }
            if (!start) exit 2
            if (!stop) stop = NR + 1
            last = stop - 1
            while (last > start && line[last] == "") last--
            for (i = start + 1; i <= last; i++) {
                if (line[i] == "### Changed") deps = i
                else if (deps && !after && line[i] ~ /^### /) after = i
                else if (!deps && !before && line[i] ~ /^### (Deprecated|Fixed|Added)$/) before = i
            }
            name = ENVIRON["NAME"]
            entry = "- " name " " ENVIRON["FROM"] " -> " ENVIRON["TO"]
            if (!deps && before) {
                for (i = 1; i <= NR; i++) {
                    if (i == before) print "### Changed\n\n" entry "\n"
                    print line[i]
                }
                exit
            } else if (!deps) {
                at = last
                entry = "\n### Changed\n\n" entry
            } else {
                at = deps
                for (i = deps + 1; i < (after ? after : last + 1); i++) {
                    split(line[i], part, " ")
                    if (part[1] == "-" && part[2] == name && part[4] == "->" && (part[5] == ENVIRON["FROM"] || part[5] == ENVIRON["TO"])) {
                        at = 0
                        if (part[3] == ENVIRON["TO"]) {
                            for (j = deps + 1; j < (after ? after : last + 1); j++) if (j != i && line[j] ~ /^- /) kept++
                            if (kept) drop[i] = 1
                            else for (j = (after || line[deps - 1] != "" ? deps : deps - 1); j <= (after ? after - 1 : last); j++) drop[j] = 1
                            break
                        }
                        pulls = match(line[i], / \(#[0-9, #]+\)$/) ? substr(line[i], RSTART) : ""
                        line[i] = "- " name " " part[3] " -> " ENVIRON["TO"] pulls
                        break
                    }
                    if (line[i] ~ /^- /) at = i
                }
                if (at == deps) entry = "\n" entry
            }
            for (i = 1; i <= NR; i++) {
                if (!drop[i]) print line[i]
                if (i == at) print entry
            }
        }' || die "$FILE has no Unreleased section"
}

merged() {
    dir=$(dirname "$FILE")
    git -C "$dir" rev-parse --git-dir >/dev/null 2>&1 || return 0
    [ "$(git -C "$dir" rev-parse --is-shallow-repository)" = false ] || die "the pull request numbers need the full history, this clone is shallow"
    range=HEAD
    last=$(sed -n 's|^\[Unreleased\]: .*/compare/\(.*\)\.\.\.HEAD$|\1|p' "$FILE")
    if [ -n "$last" ]; then
        git -C "$dir" rev-parse -q --verify "refs/tags/$last" >/dev/null || die "the tag $last of the last release is missing"
        range="$last..HEAD"
    fi
    git -C "$dir" log --format='commit %s' -U0 "$range" -- "$(basename "$FILE")" | awk '
        /^commit / { pull = match($0, / \(#[0-9]+\)$/) ? substr($0, RSTART + 3, RLENGTH - 4) : "" }
        pull && /^\+- / && $4 == "->" { print $2, pull }'
}

above_last() {
    last=$(awk -F '[][]' '/^## \[[0-9]+\.[0-9]+\.[0-9]+\]/ { print $2; exit }' "$FILE")
    [ -z "$last" ] || awk -v a="${1%%-*}" -v b="$last" 'BEGIN {
        split(a, x, "."); split(b, y, ".")
        for (i = 1; i <= 3; i++) if (x[i] + 0 != y[i] + 0) exit x[i] + 0 < y[i] + 0
        exit 1
    }' || die "$1 is not higher than the last release $last"
}

release() {
    version=$1
    day=${2:-$(date -u +%F)}
    named=$(sed -n 's/^## \[Unreleased\] (\(.*\))$/\1/p' "$FILE")
    [ -z "$named" ] || [ "${version%%-*}" = "$named" ] || die "the Unreleased heading names $named, not $version"
    case $version in
    *-*)
        echo "$version" | grep -Eq '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)-(alpha|beta|rc)\.(0|[1-9][0-9]*)$' || die "$version is not a version such as 1.2.3 or 1.2.3-rc.1"
        if grep -qF "## [${version%%-*}]" "$FILE"; then die "${version%%-*} is in $FILE already"; fi
        above_last "$version"
        notes "$version" >/dev/null
        return 0
        ;;
    esac
    echo "$version" | grep -Eq '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' || die "$version is not a version such as 1.2.3 or 1.2.3-rc.1"
    if grep -qF "## [$version]" "$FILE"; then die "$version is in $FILE already"; fi
    above_last "$version"
    MERGED=$(merged)
    export VERSION="$version" DAY="$day" MERGED
    # shellcheck disable=SC2016
    rewrite '
        function numbered(text,    part, all, found, count, i, j, swap, list) {
            split(text, part, " ")
            all = merged[part[2]]
            if (match(text, / \(#[0-9, #]+\)$/)) {
                all = all " " substr(text, RSTART + 2, RLENGTH - 3)
                text = substr(text, 1, RSTART - 1)
            }
            gsub(/[#,]/, "", all)
            count = split(all, found, " ")
            for (i = 1; i <= count; i++) {
                for (j = i + 1; j <= count; j++) {
                    if (found[j] + 0 < found[i] + 0) { swap = found[i]; found[i] = found[j]; found[j] = swap }
                }
            }
            for (i = 1; i <= count; i++) {
                if (i == 1 || found[i] != found[i - 1]) list = list (list ? ", " : "") "#" found[i]
            }
            return text (list ? " (" list ")" : "")
        }
        function linked(text, at, size,    group, paren, tail, count, part, i, list) {
            group = substr(text, at, size)
            paren = index(group, ")")
            tail = substr(group, paren + 1)
            group = substr(group, 3, paren - 3)
            gsub(/\[|\]|#/, "", group)
            count = split(group, part, ", ")
            for (i = 1; i <= count; i++) {
                list = list (i > 1 ? ", " : "") "[#" part[i] "]"
                issue[part[i]] = 1
            }
            return substr(text, 1, at - 1) " (" list ")" tail
        }
        { line[NR] = $0 }
        END {
            for (i = 1; i <= NR; i++) {
                if (line[i] ~ /^## \[Unreleased\]/) start = i
                else if (start && !stop && line[i] ~ /^(## \[|\[[^]]+\]: )/) stop = i
                if (line[i] ~ /^\[Unreleased\]: /) link = i
            }
            if (!start) exit 2
            if (!stop) stop = NR + 1
            for (i = start + 1; i < stop; i++) if (line[i] ~ /^- /) entries++
            if (!entries) exit 3
            rows = split(ENVIRON["MERGED"], row, "\n")
            for (i = 1; i <= rows; i++) {
                if (split(row[i], pair, " ") == 2) merged[pair[1]] = merged[pair[1]] " " pair[2]
            }
            for (i = start + 1; i < stop; i++) {
                if (line[i] ~ /^### /) deps = (line[i] == "### Changed")
                else if (deps && line[i] ~ /^- [^ ]+ [^ ]+ -> /) line[i] = numbered(line[i])
            }
            if (link) {
                site = substr(line[link], length("[Unreleased]: ") + 1)
                sub(/\/(compare|commits)\/.*$/, "", site)
                for (i = 1; i <= NR; i++) {
                    if (line[i] ~ /^\[#[0-9]+\]: /) drop[i] = 1
                    else if (line[i] ~ /^- / && match(line[i], / \(\[?#[0-9]+\]?(, \[?#[0-9]+\]?)*\)\.?$/)) line[i] = linked(line[i], RSTART, RLENGTH)
                }
            }
            version = ENVIRON["VERSION"]
            for (i = 1; i <= NR; i++) {
                if (drop[i]) {
                    continue
                } else if (i == start) {
                    print "## [Unreleased]\n\n## [" version "] - " ENVIRON["DAY"]
                } else if (i == link) {
                    url = substr(line[i], length("[Unreleased]: ") + 1)
                    at = index(url, "/compare/")
                    if (at) {
                        base = substr(url, 1, at - 1)
                        previous = substr(url, at + length("/compare/"))
                        sub(/\.\.\.HEAD$/, "", previous)
                        print "[Unreleased]: " base "/compare/v" version "...HEAD"
                        print "[" version "]: " base "/compare/" previous "...v" version
                    } else {
                        base = url
                        sub(/\/commits\/.*$/, "", base)
                        print "[Unreleased]: " base "/compare/v" version "...HEAD"
                        print "[" version "]: " base "/releases/tag/v" version
                    }
                } else {
                    print line[i]
                }
            }
            for (number in issue) sorted[++count] = number + 0
            for (i = 1; i <= count; i++) {
                for (j = i + 1; j <= count; j++) {
                    if (sorted[j] > sorted[i]) { swap = sorted[i]; sorted[i] = sorted[j]; sorted[j] = swap }
                }
                print "[#" sorted[i] "]: " site "/issues/" sorted[i]
            }
        }' || case $? in
    3) die "nothing is listed under Unreleased in $FILE" ;;
    *) die "$FILE has no Unreleased section" ;;
    esac
}

notes() {
    export VERSION="$1"
    awk '
        BEGIN {
            version = ENVIRON["VERSION"]
            emoji["Added"] = "✨"
            emoji["Changed"] = "🔄"
            emoji["Deprecated"] = "⚠️"
            emoji["Removed"] = "🗑️"
            emoji["Fixed"] = "🐛"
            emoji["Security"] = "🔒"
        }
        index($0, "[" version "]: ") == 1 { url = substr($0, length(version) + 5) }
        index($0, "[Unreleased]: ") == 1 { head = substr($0, length("[Unreleased]: ") + 1) }
        /^(## \[|\[[^]]+\]: )/ { inside = "" }
        inside == "version" { body[++count] = $0 }
        inside == "unreleased" { next_body[++next_count] = $0 }
        index($0, "## [" version "]") == 1 { inside = "version"; found = 1 }
        index($0, "## [Unreleased]") == 1 { inside = "unreleased" }
        END {
            if (!found) {
                if (version !~ /^[0-9]+\.[0-9]+\.[0-9]+-/) exit 2
                for (i = 1; i <= next_count; i++) body[i] = next_body[i]
                count = next_count
                url = head
                sub(/\.\.\.HEAD$/, "...v" version, url)
            }
            while (count && body[count] == "") count--
            first = 1
            while (first <= count && body[first] == "") first++
            if (first > count) exit (found ? 3 : 4)
            for (i = first; i <= count; i++) {
                text = body[i]
                if (text ~ /^### /) {
                    name = substr(text, 5)
                    text = "## " (name in emoji ? emoji[name] " " : "") name
                }
                gsub(/ -> /, " → ", text)
                while (match(text, /\[#[0-9]+\]/)) text = substr(text, 1, RSTART - 1) substr(text, RSTART + 1, RLENGTH - 2) substr(text, RSTART + RLENGTH)
                print text
            }
            at = index(url, "/compare/")
            if (at) print "\n**Full changelog:** [" substr(url, at + length("/compare/")) "](" url ")"
        }' "$FILE" || case $? in
    3) die "nothing is listed under $1 in $FILE" ;;
    4) die "nothing is listed under Unreleased in $FILE" ;;
    *) die "$FILE has no section for $1" ;;
    esac
}

check() {
    # shellcheck disable=SC2016
    LC_ALL=C awk '
        function fail(at, text) {
            if (ENVIRON["GITHUB_ACTIONS"] != "") printf "::error file=%s,line=%d::%s\n", FILENAME, at, text > "/dev/stderr"
            else print "changelog: line " at " of " FILENAME ": " text > "/dev/stderr"
            failed = 1
        }
        function finish() { if (type != "" && !entries) fail(heading, "\"" type "\" has no entries") }
        function settle() { if (release != "" && !listed) fail(at[release], "release " release " has no entries"); release = "" }
        function higher(a, b,    x, y, i) {
            split(a, x, "."); split(b, y, ".")
            for (i = 1; i <= 3; i++) if (x[i] + 0 != y[i] + 0) return x[i] + 0 > y[i] + 0
            return 0
        }
        BEGIN {
            split("Security Removed Changed Deprecated Fixed Added", order, " ")
            for (i = 1; i <= 6; i++) rank[order[i]] = i
        }
        /^## \[|^\[[^]]+\]: / { settle() }
        /^## \[/ && !/^## \[Unreleased\]/ {
            release = substr($0, 5); sub(/\].*/, "", release); at[release] = NR; listed = 0; releases[++count] = release
            if ($0 !~ /^## \[[^]]+\] - [0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$/) fail(NR, "a release heading looks like \"## [1.2.3] - 2026-01-31\"")
        }
        release != "" && /^- / { listed++ }
        /^\[[^]]+\]: / { name = substr($0, 2); sub(/\]: .*/, "", name); link[name] = NR }
        /^## \[Unreleased\]/ {
            if ($0 ~ /^## \[Unreleased\] [(](0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)[)]$/) { upcoming = substr($0, 18, length($0) - 18); upcoming_at = NR }
            else if ($0 != "## [Unreleased]") fail(NR, "an Unreleased heading looks like \"## [Unreleased]\" or \"## [Unreleased] (1.2.3)\"")
            unreleased = found = 1
            next
        }
        /^## \[|^\[[^]]+\]: / { if (unreleased) finish(); unreleased = 0 }
        !unreleased || /^$/ { next }
        /^### / {
            finish()
            type = substr($0, 5); heading = NR; entries = 0
            if (!(type in rank)) fail(NR, "\"" type "\" is not a section, the sections are Security, Removed, Changed, Deprecated, Fixed and Added")
            else if (rank[type] <= last) fail(NR, "\"" type "\" is out of order, the order is Security, Removed, Changed, Deprecated, Fixed, Added")
            else last = rank[type]
            next
        }
        type == "" {
            if (/^- /) fail(NR, "an entry goes under one of the sections, not directly under the release")
            next
        }
        !/^- [^ ]/ { fail(NR, "an entry is one line that starts with \"- \""); next }
        {
            entries++
            if (index($0, "**Breaking:**") && index($0, "- **Breaking:** ") != 1) fail(NR, "**Breaking:** starts the entry")
            else if (index($0, "**Breaking:**") && type != "Changed" && type != "Removed") fail(NR, "a breaking change goes under Changed or Removed")
            if ($0 ~ /\360|\342(\206|\207|\214\232|\214\233|\217|\227\275|\227\276|[\230-\237]|\244|\245|\254|\255|\256|\257)|\357\270\217/) fail(NR, "no emojis or arrows, write -> between versions")
        }
        END {
            if (unreleased) finish()
            settle()
            if (upcoming != "" && count && !higher(upcoming, releases[1])) fail(upcoming_at, upcoming " is not higher than the last release " releases[1])
            if (!found) fail(NR, "there is no Unreleased section")
            else if (!("Unreleased" in link)) fail(NR, "there is no [Unreleased] link at the bottom")
            for (i = 1; i <= count; i++) if (!(releases[i] in link)) fail(at[releases[i]], "release " releases[i] " has no link at the bottom")
            for (name in link) if (name ~ /^[0-9]/ && !(name in at)) fail(link[name], "the link for " name " has no release section")
            exit failed
        }' "$FILE"
}

case "${1:-}" in
check)
    [ $# -eq 1 ] || die "usage: changelog.sh check"
    check
    ;;
dependency)
    if [ -n "${RENOVATE_POST_UPGRADE_COMMAND_DATA_FILE:-}" ]; then
        while IFS='	' read -r name from to || [ -n "$name" ]; do
            if [ -n "$from" ] && [ -n "$to" ]; then dependency "$name" "$from" "$to"; fi
        done <"$RENOVATE_POST_UPGRADE_COMMAND_DATA_FILE"
    else
        [ $# -eq 4 ] || die "usage: changelog.sh dependency NAME FROM TO"
        dependency "$2" "$3" "$4"
    fi
    ;;
release)
    [ $# -ge 2 ] || die "usage: changelog.sh release VERSION [DATE]"
    release "$2" "${3:-}"
    ;;
notes)
    [ $# -eq 2 ] || die "usage: changelog.sh notes VERSION"
    notes "$2"
    ;;
*)
    die "usage: changelog.sh check | dependency NAME FROM TO | release VERSION [DATE] | notes VERSION"
    ;;
esac
