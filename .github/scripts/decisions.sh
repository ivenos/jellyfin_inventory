#!/bin/sh
# Checks the table in docs/decisions/README.md against the decision files next to it.
set -eu

DIR="${DECISIONS:-docs/decisions}"
README="$DIR/README.md"

[ -f "$README" ] || {
    echo "decisions: $README is missing" >&2
    exit 1
}
set -- "$DIR"/[0-9][0-9][0-9][0-9]-*.md
[ -e "$1" ] || set --

awk -v readme="$README" -v dir="$DIR" '
    function err(file, line, msg) {
        errors++
        if (ENVIRON["GITHUB_ACTIONS"] != "") printf "::error file=%s,line=%d::%s\n", file, line, msg
        else printf "%s:%d: %s\n", file, line, msg
    }
    function trim(s) {
        gsub(/^[ \t]+|[ \t]+$/, "", s)
        return s
    }
    function unquote(s) {
        s = trim(s)
        if (s ~ /^".*"$/ || s ~ /^\047.*\047$/) s = substr(s, 2, length(s) - 2)
        return s
    }
    FNR == 1 {
        base = FILENAME
        sub(/.*\//, "", base)
        front = 0
        titled = 0
        if (FILENAME != readme) {
            files[base] = FILENAME
            fid[base] = "ADR-" substr(base, 1, 4)
        }
    }
    FILENAME == readme && /^[ \t]*\|/ {
        if (!header) {
            header = 1
            next
        }
        if ($0 ~ /^[ \t]*\|[-:| \t]*$/) next
        row = $0
        sub(/^[ \t]+/, "", row)
        gsub(/\\\|/, "\001", row)
        n = split(row, cell, "|")
        if (n != 7 || trim(cell[1]) != "" || trim(cell[7]) != "") {
            err(readme, FNR, "a row has the five cells ID, Decision, Status, Date and Source")
            next
        }
        id = trim(cell[2])
        decision = trim(cell[3])
        status = trim(cell[4])
        date = trim(cell[5])
        gsub(/\001/, "|", decision)
        if (decision == "") err(readme, FNR, "a row has no decision")
        if (id !~ /^ADR-[0-9][0-9][0-9][0-9]$/) {
            err(readme, FNR, "the ID \"" id "\" is not of the form ADR-0001")
            next
        }
        if (id in line) err(readme, FNR, id " is in the table twice")
        else if (id <= last) err(readme, FNR, id " comes after " last ", the IDs go up")
        if (id > last) last = id
        line[id] = FNR
        rstatus[id] = status
        rdate[id] = date
        if (status ~ /^superseded by ADR-[0-9][0-9][0-9][0-9]$/) superseded[id] = substr(status, 15)
        else if (status !~ /^(proposed|accepted|rejected|deprecated)$/)
            err(readme, FNR, "the status of " id " is not proposed, accepted, rejected, deprecated or superseded by ADR-0001")
        if (date !~ /^[0-9][0-9][0-9][0-9]-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])$/)
            err(readme, FNR, "the date of " id " is not of the form 2026-01-31")
        if (decision ~ /^\[[^]]*\]\([^)]*\.md\)$/) {
            title = decision
            sub(/\]\([^)]*\)$/, "", title)
            target = decision
            sub(/^.*\]\(/, "", target)
            sub(/\)$/, "", target)
            rtitle[id] = substr(title, 2)
            rtarget[id] = target
        }
        next
    }
    FILENAME != readme && FNR == 1 && $0 == "---" {
        front = 1
        next
    }
    FILENAME != readme && front {
        if ($0 == "---") front = 0
        else if ($0 ~ /^status:/) { fstatus[base] = unquote(substr($0, 8)); fstatusline[base] = FNR }
        else if ($0 ~ /^date:/) { fdate[base] = unquote(substr($0, 6)); fdateline[base] = FNR }
        next
    }
    FILENAME != readme && !titled && /^# / {
        ftitle[base] = trim(substr($0, 3))
        ftitleline[base] = FNR
        titled = 1
    }
    END {
        for (id in rtarget) {
            target = rtarget[id]
            if (!(target in files)) {
                err(readme, line[id], id " links " target ", which is not a decision file in " dir)
                continue
            }
            linked[target] = id
            if (fid[target] != id) err(readme, line[id], id " links " target ", which belongs to " fid[target])
        }
        for (base in files) {
            file = files[base]
            id = fid[base]
            if (!(id in line)) {
                err(file, 1, "the table in " readme " has no row " id)
                continue
            }
            if (linked[base] != id) {
                err(readme, line[id], "the decision of " id " is not a link to " base)
                continue
            }
            if (!(base in fstatus)) err(file, 1, "the front matter has no status")
            else if (fstatus[base] != rstatus[id]) err(readme, line[id], "the status of " id " is \"" rstatus[id] "\" here and \"" fstatus[base] "\" in " base)
            if (!(base in fdate)) err(file, 1, "the front matter has no date")
            else if (fdate[base] != rdate[id]) err(readme, line[id], "the date of " id " is " rdate[id] " here and " fdate[base] " in " base)
            if (!(base in ftitle)) err(file, 1, "the file has no title")
            else if (ftitle[base] != rtitle[id]) err(readme, line[id], "the title of " id " differs from the title in " base)
        }
        for (id in superseded)
            if (superseded[id] <= id) err(readme, line[id], id " is superseded by " superseded[id] ", which is not newer")
            else if (!(superseded[id] in line)) err(readme, line[id], id " is superseded by " superseded[id] ", which is not in the table")
        exit errors > 0
    }
' "$README" "$@"
