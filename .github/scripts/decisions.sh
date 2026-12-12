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
    function day(s,    year, month, last) {
        if (s !~ /^[0-9][0-9][0-9][0-9]-[0-9][0-9]-[0-9][0-9]$/) return 0
        year = substr(s, 1, 4) + 0
        month = substr(s, 6, 2) + 0
        if (month < 1 || month > 12) return 0
        last = substr("312831303130313130313031", 2 * month - 1, 2) + 0
        if (month == 2 && year % 4 == 0 && (year % 100 || year % 400 == 0)) last = 29
        return substr(s, 9, 2) + 0 >= 1 && substr(s, 9, 2) + 0 <= last
    }
    function unquote(s) {
        s = trim(s)
        if (s ~ /^".*"$/ || s ~ /^\047.*\047$/) s = substr(s, 2, length(s) - 2)
        return s
    }
    BEGIN {
        for (i = 1; i < ARGC; i++) {
            if (ARGV[i] == readme) continue
            base = ARGV[i]
            sub(/.*\//, "", base)
            files[base] = ARGV[i]
            fid[base] = "ADR-" substr(base, 1, 4)
        }
    }
    FNR == 1 {
        base = FILENAME
        sub(/.*\//, "", base)
        front = 0
        titled = 0
    }
    FILENAME == readme && /^[ \t]*\|/ {
        row = $0
        sub(/^[ \t]+/, "", row)
        gsub(/\\\|/, "\001", row)
        n = split(row, cell, "|")
        if (!header) {
            header = 1
            if (n != 6 || trim(cell[2]) != "ID" || trim(cell[3]) != "Decision" || trim(cell[4]) != "Date" || trim(cell[5]) != "Source")
                err(readme, FNR, "the header is not | ID | Decision | Date | Source |")
            next
        }
        if ($0 ~ /^[ \t]*\|[-:| \t]*$/) next
        if (n != 6 || trim(cell[1]) != "" || trim(cell[6]) != "") {
            err(readme, FNR, "a row has the four cells ID, Decision, Date and Source")
            next
        }
        id = trim(cell[2])
        decision = trim(cell[3])
        date = trim(cell[4])
        source = trim(cell[5])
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
        rdate[id] = date
        if (!day(date)) err(readme, FNR, "the date of " id " is not a day such as 2026-01-31")
        if (source != "" && source !~ /^\[[^]]+\]\(https:\/\/[^ )]+\)(, \[[^]]+\]\(https:\/\/[^ )]+\))*$/)
            err(readme, FNR, "the source of " id " is not a link with the full URL of an issue or pull request")
        if (decision ~ /^Replaced by ADR-[0-9][0-9][0-9][0-9]\./) {
            replaced[id] = substr(decision, 13, 8)
            decision = trim(substr(decision, 22))
            if (decision ~ /^~~.*~~$/ && length(decision) >= 4) decision = trim(substr(decision, 3, length(decision) - 4))
            else if (decision != "") err(readme, FNR, "the decision of " id " is not struck through after Replaced by " replaced[id] ".")
            if (decision == "") err(readme, FNR, "the decision of " id " is missing after Replaced by " replaced[id] ".")
        } else if (decision ~ /^[Rr]eplaced by/)
            err(readme, FNR, "the decision of " id " starts with Replaced by but not with Replaced by ADR-0001.")
        else if (decision ~ /^~~.*~~$/)
            err(readme, FNR, "the decision of " id " is struck through without Replaced by ADR-0001. in front")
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
        else if ($0 ~ /^status:/) err(FILENAME, FNR, "the front matter has a status, but only the date goes there")
        else if ($0 ~ /^date:/) fdate[base] = unquote(substr($0, 6))
        next
    }
    FILENAME != readme && !titled && /^# / {
        ftitle[base] = trim(substr($0, 3))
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
            if (!(base in fdate)) err(file, 1, "the front matter has no date")
            else if (fdate[base] != rdate[id]) err(readme, line[id], "the date of " id " is " rdate[id] " here and " fdate[base] " in " base)
            if (!(base in ftitle)) err(file, 1, "the file has no title")
            else if (ftitle[base] != rtitle[id]) err(readme, line[id], "the title of " id " differs from the title in " base)
        }
        for (id in replaced)
            if (replaced[id] <= id) err(readme, line[id], id " is replaced by " replaced[id] ", which is not newer")
            else if (!(replaced[id] in line)) err(readme, line[id], id " is replaced by " replaced[id] ", which is not in the table")
        exit errors > 0
    }
' "$README" "$@"
